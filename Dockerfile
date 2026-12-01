# ============================================================================
# DynamicAI - Multi-Stage Dockerfile (.NET 8 API-Only Production Image)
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

# Create non-root user for security
RUN adduser --disabled-password --gecos "" appuser

# Copy published .NET application with ownership directly (avoids duplicate chown layer)
COPY --chown=appuser:appuser --from=backend-build /app/publish .

# Switch to non-root user
USER appuser

# Expose port (Kestrel default for non-root)
EXPOSE 8080

# Set environment variables
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production

# Health check using bash /dev/tcp against /aiquery/ping (curl is not installed in aspnet:8.0)
HEALTHCHECK --interval=30s --timeout=10s --start-period=5s --retries=3 \
    CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /aiquery/ping HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && grep -q "200 OK" <&3' || exit 1

# Entry point
ENTRYPOINT ["dotnet", "DynamicAi.Api.dll"]
