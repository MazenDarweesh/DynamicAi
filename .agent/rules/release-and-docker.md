# Release & Production Docker Standard (DynamicAi)

Every release, Docker image build, or production deployment task in this repository MUST follow these standards automatically:

## 1. Pre-Build Gate
- Before building or tagging a release image, run the full automated test suite (after stopping any local `DynamicAi.Api` process locking DLLs):
  - `$env:DOTNET_ROLL_FORWARD='Major'; dotnet test DynamicAi.sln --no-restore` (`0` failed, `0` skipped, `0` build warnings/errors).

## 2. Database Migration Sync
- Whenever any EF Core entity or migration under `src/DynamicAi.Infrastructure/Migrations/` is added or modified, regenerate the idempotent production SQL script:
  - `$env:DOTNET_ROLL_FORWARD='Major'; dotnet ef migrations script --idempotent --project src/DynamicAi.Infrastructure --startup-project src/DynamicAi.Api -o docs/docker/dynamicai_appdb_migration.sql`

## 3. Docker Image Speed & Compatibility Rules
- **API-Only Production Image:** Keep `Dockerfile` as a 2-stage `.NET 8 API-Only` image; NEVER include `frontend/` (Angular POC UI) in the production container, and keep `frontend/` excluded in `.dockerignore`.
- **Base Image Compatibility:** Stay on `mcr.microsoft.com/dotnet/aspnet:8.0` (Debian) rather than Alpine unless explicitly approved, to guarantee full ICU/Arabic collation and `Microsoft.Data.SqlClient` native compatibility.
- **Publish Optimization & Non-Root Layer:** Keep `ARG TARGETRID=linux-x64`, `dotnet restore -r ${TARGETRID} -p:PublishReadyToRun=true`, `dotnet publish -c Release -r ${TARGETRID} --self-contained false --no-restore -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -p:UseAppHost=false`, and single-layer `COPY --chown=appuser:appuser --from=backend-build /app/publish .` (never add a separate `RUN chown -R` layer).
- **Reverse Proxy & Healthcheck:** Preserve `ASPNETCORE_URLS=http://+:8080` and the `/aiquery/ping` HTTP healthcheck; keep `Hosting:EnableHttpsRedirection=false` behind TLS reverse proxies (`Hosting:TrustForwardedHeaders=true`) and support optional sub-path hosting via `Hosting:PathBase` (`PATH_BASE`).
- **Zero Secrets in Git/Image:** NEVER store passwords, API keys, or `.env` files in `appsettings.json`, `Dockerfile`, or `.md` files (use `user-secrets` locally and `.env` / environment variables in containers).

## 4. Tagging & Rollout Checklist
1. Bump the image version tag consistently (e.g., `v2.1.0` -> `v2.1.1`) across `docker-compose.prod.yml`, `docker-compose.yml`, `docs/docker/DOCKER_BUILD_GUIDE.md`, and `docs/docker/DOCKER_TEAM_GUIDE.md`.
2. Validate Compose configs cleanly:
   - `docker compose -f docker-compose.yml --env-file .env.example config -q`
   - `docker compose -f docker-compose.prod.yml --env-file .env.example config -q`
3. Build locally and verify ReadyToRun + image size:
   - `docker build -t mazendarweesh/dynamicai:<tag> -f Dockerfile .`
4. Only run `docker push` (or `git commit` / `git push`) when explicitly approved by the user.
5. Hand off to the deployer only the 4 release artifacts (plus the pushed tag): `docker-compose.prod.yml`, `.env.example`, `docs/docker/dynamicai_appdb_migration.sql` (run once if schema changed), and `docs/docker/DOCKER_TEAM_GUIDE.md`.

## 5. Documentation Hygiene
- NEVER put `file:///` links or real secrets/tokens inside `.md` files.
