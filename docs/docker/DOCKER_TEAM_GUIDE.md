# DynamicAi v2.1 — Production Deployment Guide

> [!IMPORTANT]
> Never store real passwords, Gemini keys, or API keys in Git or `appsettings.json`. All production secrets go only in `.env` on the target server.

---

## 📦 Files to Hand Off to the Deployer

When pulling the prebuilt image (`mazendarweesh/dynamicai:v2.1.0`), share **only these 4 files** (no source code needed):

1. `docker-compose.prod.yml`
2. `.env.example` *(all optional tuning settings are documented inside it)*
3. `dynamicai_appdb_migration.sql` *(located at `docs/docker/dynamicai_appdb_migration.sql` — idempotent SQL script for `DynamicAi_AppDb`)*
4. `DOCKER_TEAM_GUIDE.md` *(this runbook)*

---

## 🚀 Production Steps (Docker)

### Step 1 — Create `DynamicAi_AppDb` Tables (Once per Environment)

1. Create an empty database `DynamicAi_AppDb` (with a dedicated SQL login) on your production SQL Server.
2. Execute `dynamicai_appdb_migration.sql` against `DynamicAi_AppDb`.

### Step 2 — Create & Fill `.env`

```bash
cp .env.example .env
```

Set these **required** values in `.env`:

| Variable | What to Put |
| :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `APP_DB_CONNECTION_STRING` | Connection string to production `DynamicAi_AppDb` |
| `GEMINI_API_KEY` | Production Google Gemini API key |
| `ERP_API_KEY` | Strong random 32+ char key *(role `Integration` — give this to ERP backend)* |
| `ADMIN_API_KEY` | Different strong random 32+ char key *(role `Admin` — keep private)* |
| `DAILY_BUDGET_USD` | Daily LLM spend cap in USD (recommended: `10.00`+) |
| `ALLOWED_LEGACY_SERVER_0` | ERP SQL Server IP/hostname *(prevents arbitrary DB connections)* |
| `TABLE_WHITELIST_MODE` | `AuditOnly` for day-1 rollout, then `Strict` |
| `PATH_BASE` | Optional URL sub-path (leave empty for root domain; e.g. `/ai` if proxy keeps prefix) |
| `ALLOWED_HOSTS` | Production domain (e.g. `ai.company.com`) |

### Step 3 — Start Container

```bash
docker compose -f docker-compose.prod.yml --env-file .env pull
docker compose -f docker-compose.prod.yml --env-file .env up -d
```

### Step 4 — Reverse Proxy (HTTPS) & Firewall

1. Put **Nginx / IIS / Traefik** in front of container port **`8080`** to terminate SSL (`https://ai.company.com`) and forward `X-Forwarded-For` + `X-Forwarded-Proto`.
   - Keep `TRUST_FORWARDED_HEADERS="true"` and `ENABLE_HTTPS_REDIRECTION="false"` (so internal container HTTP healthcheck on `:8080` succeeds).
2. Allow outbound TCP `1433` from the DynamicAi server to the **ERP SQL Server only**.

### Step 5 — Verify

```bash
docker compose -f docker-compose.prod.yml ps
curl http://localhost:8080/AIQuery/ping
# Expected: 200 OK -> {"message":"Pong",...}
```

---

## 💻 Local Dev Stack (`docker-compose.yml`)

```bash
cp .env.example .env   # set SA_PASSWORD, GEMINI_API_KEY, ERP_API_KEY, ADMIN_API_KEY
docker compose up -d
# Optional OpenTelemetry UI on http://localhost:18888 (set OTLP_ENABLED=true):
docker compose --profile observability up -d
```

---

## 🖥️ Non-Docker Publish (IIS / Linux `systemd`)

```powershell
npm --prefix frontend/DynamicAi.UI run build -- --configuration production
dotnet publish src/DynamicAi.Api/DynamicAi.Api.csproj -c Release -o ./publish
# Copy frontend/DynamicAi.UI/dist/DynamicAi.UI/browser/* into ./publish/wwwroot if hosting UI together
```

Provide the same `.env` key names using `__` (e.g. `ConnectionStrings__AppDbContextConnection`, `Gemini__ApiKey`, `Auth__ApiKeys__0__Key`, `Auth__ApiKeys__1__Key`) as OS/IIS/systemd environment variables, with `ASPNETCORE_ENVIRONMENT=Production`.
