# ============================================================================
# DynamicAI - Multi-Stage Dockerfile (.NET 8 API-Only Production Image)
# ============================================================================
# RELEASE & AI MAINTAINER NOTE — Read `.agent/rules/release-and-docker.md` and
# `docs/docker/DOCKER_BUILD_GUIDE.md` before modifying or releasing a new tag:
#   1. Run full test suite first (`dotnet test DynamicAi.sln --no-restore`).
#   2. Keep this image API-only (never copy `frontend/`; keep it in `.dockerignore`).
#   3. Stay on Debian `aspnet:8.0` for full Arabic ICU & SqlClient compatibility.
#   4. Keep `PublishReadyToRun=true` on both restore & publish, `-p:DebugType=None`,
#      and single-layer `COPY --chown=appuser:appuser` (no extra `RUN chown -R`).
#   5. If EF Core migrations changed, regenerate `docs/docker/dynamicai_appdb_migration.sql`
#      and bump the image tag across `docker-compose*.yml` & `docs/docker/*`.
# ============================================================================

# Stage 1: Build .NET Backend
# ----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS backend-build
ARG TARGETRID=linux-x64
WORKDIR /src

# Copy solution and project files first for layer caching
COPY DynamicAi.sln .
COPY src/DynamicAi.Api/DynamicAi.Api.csproj ./src/DynamicAi.Api/
COPY src/DynamicAi.Application/DynamicAi.Application.csproj ./src/DynamicAi.Application/
COPY src/DynamicAi.Domain/DynamicAi.Domain.csproj ./src/DynamicAi.Domain/
COPY src/DynamicAi.Infrastructure/DynamicAi.Infrastructure.csproj ./src/DynamicAi.Infrastructure/

# Restore dependencies for target Linux RID with PublishReadyToRun=true so crossgen2 restores
RUN dotnet restore src/DynamicAi.Api/DynamicAi.Api.csproj -r ${TARGETRID} -p:PublishReadyToRun=true

# Copy all source files
COPY src/DynamicAi.Api/ ./src/DynamicAi.Api/
COPY src/DynamicAi.Application/ ./src/DynamicAi.Application/
COPY src/DynamicAi.Domain/ ./src/DynamicAi.Domain/
COPY src/DynamicAi.Infrastructure/ ./src/DynamicAi.Infrastructure/

# Publish Release ReadyToRun build without debug symbols (.pdb) for faster cold start
WORKDIR /src/src/DynamicAi.Api
RUN dotnet publish -c Release -r ${TARGETRID} --self-contained false -o /app/publish --no-restore \
    -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -p:UseAppHost=false

# Stage 2: Final Runtime Image
# ----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Create non-root user and pre-create writable runtime directories (App_Data, logs)
# before copying published binaries so single-layer COPY --chown avoids duplicate layers
RUN adduser --disabled-password --gecos "" appuser \
    && mkdir -p /app/App_Data /app/logs /home/appuser/.aspnet/DataProtection-Keys \
    && chown -R appuser:appuser /app /home/appuser

# Copy published .NET application with ownership directly (avoids duplicate chown layer)
COPY --chown=appuser:appuser --from=backend-build /app/publish .

# Switch to non-root user
USER appuser

# Expose port (Kestrel default for non-root)
EXPOSE 8080

# Set environment variables (clear base ASPNETCORE_HTTP_PORTS to avoid override warning)
ENV ASPNETCORE_HTTP_PORTS=
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production

# Health check using bash /dev/tcp against /aiquery/ping (curl is not installed in aspnet:8.0)
HEALTHCHECK --interval=30s --timeout=10s --start-period=5s --retries=3 \
    CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /aiquery/ping HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && grep -q "200 OK" <&3' || exit 1

# Entry point
ENTRYPOINT ["dotnet", "DynamicAi.Api.dll"]
