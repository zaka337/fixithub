# FixItHub

Zaka Ullah Waheed, roll number 230991, Full Stack Web Development Lab, Fall 2026.
FixItHub is a maintenance-request system for a residential complex: **Residents** report problems, a **Coordinator** assigns **Technicians**, Technicians record work. The core workflow (requests, assignment, offline drafts, sync) is extended with a data-source strategy, caching, a container backend, automated tests, a grounded AI assistant and deployment files.

## 1. Versions

| Part | Version |
|---|---|
| .NET SDK / runtime | 10.0.x (`global.json` pins 10.0.100, rolls forward) |
| ASP.NET Core, EF Core | 10.0.15 |
| Npgsql EF provider | 10.0.4 (PostgreSQL 17) |
| Redis | 7 (StackExchange.Redis via `Microsoft.Extensions.Caching.StackExchangeRedis`) |
| .NET MAUI Blazor Hybrid client | Windows target (`net10.0-windows10.0.19041.0`) |
| Test stack | xunit.v3, Moq 4.20.72, bUnit 2.15.2, FakeTimeProvider 10.11.1 |
| Markdown | Markdig 1.6.0 (raw HTML disabled) |
| AI client | official `OpenAI` 2.15.0 package (any OpenAI-compatible endpoint) |
| Docker | Docker Desktop 29.x, Compose v2 |

## 2. Solution layout

```
src/
  FixItHub.Domain                 entities, enums, Result types (no dependencies)
  FixItHub.Application            services, ports (interfaces), DTOs, caching ports, assistant (RAG)
  FixItHub.Infrastructure         EF Core + PostgreSQL, repositories, Identity/JWT, memory + Redis caches, AI providers, seed
  FixItHub.Presentation.Api       minimal API, health endpoints, Dockerfile, appsettings.*.json
  FixItHub.Infrastructure.Client  HTTP clients, SQLite local DB, read cache, strategies, decorators (client side)
  FixItHub.UI                     Razor class library: shared components (testable with bUnit)
  FixItHub.Presentation.Client    MAUI Blazor Hybrid app (pages, layout, environment settings)
tests/FixItHub.Tests              xUnit + Moq + bUnit (+ API integration tests on SQLite)
docker-compose.yml  .env.example  .dockerignore  scripts/new-dev-cert.ps1
docs/                             test report, requirement map, Azure and release notes, evidence
```

## 3. Setup and commands

### 3.1 Local development (PostgreSQL installed, Redis optional)

```powershell
.\setup-dev-secrets.ps1
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=fixithub;Username=fixithub;Password=<your password>" --project src/FixItHub.Presentation.Api
dotnet run --project src/FixItHub.Presentation.Api --launch-profile http
```

`setup-dev-secrets.ps1` stores `Jwt:Key` and `Seed:DefaultPassword` in User Secrets (outside the repository). The API migrates, seeds and serves `http://localhost:5150`.
Without Redis (`Redis:ConnectionString` empty) an in-process distributed cache is used, so the app still runs.
Run the client: `dotnet run --project src/FixItHub.Presentation.Client -f net10.0-windows10.0.19041.0` (environment **Local** in Debug).

### 3.2 Docker (API + PostgreSQL + Redis, HTTPS)

```powershell
Copy-Item .env.example .env
.\scripts\new-dev-cert.ps1 -CertPassword "<same value as CERT_PASSWORD in .env>"
docker compose up --build -d
docker compose ps
curl.exe https://localhost:8443/health/ready
```

Edit `.env` first: every value is a placeholder and the file is git-ignored. `new-dev-cert.ps1` creates `./certs/fixithub.pfx` (ignored, never submitted) and trusts it on this machine. `/health/ready` answers `{"status":"ready"}`.

How it works: `postgres` and `redis` have health checks; the `api` starts only when both are healthy, applies the EF migrations and seeds the demo data, then reports ready on `/health/ready`. PostgreSQL data lives in the **named volume `fixithub-pgdata`** and survives `docker compose down`; `docker compose down -v` deletes it. The API serves **HTTPS on 8443** with a certificate mounted read-only from `./certs`; certificate validation is never disabled. Plain HTTP 8080 exists only inside the container for the health probe and is not published. No certificate, key or password is baked into the image or submitted.

Client against the container: set `FIXITHUB_ENVIRONMENT=Docker` before starting the client (3.4).

Troubleshooting:

| Symptom | Cause / fix |
|---|---|
| `required variable ... is missing` | `.env` is missing or a value is empty: copy `.env.example`. |
| API restarts, log says certificate password wrong | `CERT_PASSWORD` differs from the one used with `new-dev-cert.ps1`. Recreate the cert. |
| `api` stays `starting` | PostgreSQL is not healthy yet or the migration failed: `docker compose logs api postgres`. |
| Browser or client says certificate not trusted | run `dotnet dev-certs https --trust` (the script does it) and restart the client. |
| Port 8443 busy | change the left side of `"8443:8443"` in `docker-compose.yml` and the client URL. |
| Need a clean database | `docker compose down -v`, then `up` again (re-seeds). |
| Redis stopped | the API keeps working: the Coordinator summary falls back to the database (section 6). |

**Troubleshooting (Windows).** If Docker Desktop will not open and `%LOCALAPPDATA%\Docker\log\host\com.docker.backend.exe.log` says `listening on unix://... The file cannot be accessed by the system`, a stale socket file from an earlier run blocks start-up. Quit Docker, run `wsl --shutdown`, rename `%LOCALAPPDATA%\Docker\run` and `%LOCALAPPDATA%\docker-secrets-engine` (add `.old`) and start Docker again; it recreates them. The container was verified this way (PostgreSQL 17, Redis 7, API healthy, HTTPS 8443).

### 3.3 Tests (one command, no containers, no internet, no paid AI)

```powershell
dotnet test --project tests/FixItHub.Tests
```

Result at the time of writing: **137 passed, 0 failed** (`docs/TEST_REPORT.md`).

### 3.4 Client environments

`Services/ClientEnvironment.cs` loads one embedded file chosen by the variable `FIXITHUB_ENVIRONMENT`: `Local` (default in Debug builds, `http://localhost:5150/`), `Docker` (`https://localhost:8443/`) or `Azure` (default in Release builds, `https://<app>.azurewebsites.net/`; edit `Config/clientsettings.Azure.json` once). `FIXITHUB_API_URL` overrides the address. No Razor file contains an address.

### 3.5 Demo accounts (password = `Seed:DefaultPassword`, `FixItHub#2026` with `setup-dev-secrets.ps1`)

| Role | Account |
|---|---|
| Coordinator | `coordinator@fixithub.test` |
| Technician | `hassan.raza@fixithub.test` (Plumbing, Electrical), `mariam.yousaf@fixithub.test` (Electrical, Appliance Repair) |
| Resident | `ayesha.khan@fixithub.test`, `bilal.ahmed@fixithub.test`, `sara.malik@fixithub.test` |

Seed data: 5 service categories, 2 technicians, 3 residents, 1 coordinator, **11 requests** in every status (fixed ids `00000000-0000-4000-8000-0000000000NN`, NN = 01..11), work notes with minutes, **8 knowledge entries** (KB-01..KB-08), a work note on request 06 (fridge) and the description of request 10 (peeling paint, Sara) that are **prompt-injection** attempts.

## 4. Architecture

```mermaid
flowchart LR
  subgraph Client [MAUI Blazor Hybrid client]
    Pages --> Reader[LoggingRequestReader]
    Reader --> SR[StrategyRequestReader]
    SR --> Sel[IRequestStrategySelector]
    Sel --> RS[RemoteApiRequestStrategy]
    Sel --> LS[LocalSqliteRequestStrategy]
    SR --> RC[(SQLite ReadCache)]
    LS --> RC
    Pages --> AC[AssistantChat]
  end
  RS -- HTTPS + JWT --> API
  AC -- HTTPS + JWT --> API
  subgraph Server [ASP.NET Core API]
    API --> Svc[Application services]
    Svc --> MC[IMemoryCache catalogue]
    Svc --> RD[(Redis summary)]
    Svc --> PG[(PostgreSQL)]
    Svc --> RAG[GroundingRetriever + AssistantService]
    RAG --> AI[IChatCompletionProvider: OpenAI or Offline]
  end
```

Clean Architecture: dependencies point inward (Presentation to Infrastructure/Application to Domain). The server never trusts the client: every service takes the signed-in `CurrentUser` and re-checks ownership and role.

## 5. Module 1: Strategy and Decorator (client reads)

* **Common abstraction:** `IRequestReader.SearchAsync / GetAsync(..., ReadOptions?)`.
* **Strategies** (`Infrastructure.Client/Strategies`): `RemoteApiRequestStrategy` (API, then stores the result in the SQLite copy and the read cache) and `LocalSqliteRequestStrategy` (reads the device copy; an empty copy returns an empty list with an explanatory notice, not an error).
* **Selector:** the injected `IRequestStrategySelector` chooses: remote while the network is up and the API is not in its 20 s cool-down after a failure; local otherwise. Refresh always tries the API. Pages never choose.
* **Timeout / failure fallback:** a network failure or timeout falls back to the saved copy labelled `OfflineStale` with the retrieval timestamp and a notice. **401/403 are never hidden behind cached data**: they are returned so the login / access-denied flow runs.
* **Cache scope:** every cached row is keyed by the owner user id; another user, or nobody signed in, sees nothing.
* **Decorator:** `LoggingRequestReader` records operation, source, outcome and elapsed ms in `IOperationLog` (page *Activity*), returns the same value, rethrows the same exception and keeps `OperationCanceledException`. Further decorators: `InvalidatingRequestWorkflow`, `ReadDataClearingAuthClient`, `SwitchableConnectivityService`.
* **DTO:** `RequestListView` / `RequestDetailView` carry `Source` (Remote, LocalCache, OfflineStale), `RetrievedAtUtc`, `IsStale`, `Notice`; `DataSourceBadge` shows them.
* **Offline demonstration switch:** *Activity* page, "Work offline".

## 6. Module 2: caching and invalidation

| Cache | Technology | Content | Key | Lifetime (setting) | Invalidated by |
|---|---|---|---|---|---|
| Category catalogue | `IMemoryCache` (server) | active / all categories | `fixithub:catalogue:categories:activeOnly=1` or `=0` (the filter is in the key) | `Caching:CatalogueSeconds` = 300 | category create/update/delete, technician update (after commit) |
| Coordinator summary | Redis (`IDistributedCache`) | the report | `fixithub:summary:Coordinator:report` (scope in the key, Coordinator only) | `Caching:SummarySeconds` = 60 | any request save/assign/status change, sync (after commit) |
| Client read cache | SQLite table `ReadCache` (OwnerUserId, CacheKey, RetrievedAtUtc, ExpiresAtUtc) | request lists/details | owner + `list:<query>` / `detail:<id>` | `ClientCacheOptions.ReadCacheSeconds` = 120 | own mutations, sync, Refresh, logout |

Rules: invalidation runs **after the database commit** (never before, never when the save failed); **Refresh** sends `ReadOptions(ForceRefresh)` and bypasses the cache; drafts and the sync queue are stored separately from the read cache, so **logout clears the user's read data but keeps unsynchronized work**; if **Redis is down** the call falls back to the database, `summary.redisFailure` is counted and the request still succeeds. Evidence: `GET /api/diagnostics/cache` (Coordinator only) returns `catalogue.hit/miss/dbRead`, `summary.hit/miss/dbRead`, `summary.redisFailure`, `cache.invalidation`.

## 7. Module 3: containers

See 3.2. Files: `src/FixItHub.Presentation.Api/Dockerfile` (multi-stage, non-root user, health check), `docker-compose.yml`, `.dockerignore`, `.env.example`, `appsettings.Docker.json`, `scripts/new-dev-cert.ps1`, EF migration `InitialPostgres`.

## 8. Module 5: grounded AI assistant

**Flow:** `AssistantChat` posts to `/api/assistant/conversations/{id}/messages`; `AssistantService` asks `GroundingRetriever` for authorized records, `PromptBuilder` builds the prompt, `IChatCompletionProvider` answers, citations are validated and the turn is stored. The key and the provider call exist **only on the server**.

**API contract**

| Method and route | Purpose |
|---|---|
| `GET` / `POST /api/assistant/conversations` | list the caller's conversations / create one |
| `GET` / `DELETE /api/assistant/conversations/{id}` | history / delete (404 when the caller is not the owner) |
| `POST /api/assistant/conversations/{id}/messages` body `{clientMessageId, question}` | ask; returns `{userMessage, assistant{text, sources[]}}` |
| `GET /api/assistant/sources?id=REQ:{guid}` | open a cited record; access is re-checked (403 when not allowed) |

**Retrieval (RAG):** keyword scoring over the caller's own scope (a resident sees own requests, a technician assigned ones, the coordinator all), the latest work notes, the active categories and the knowledge base. Source ids: `REQ:{id}`, `NOTE:{reqId}/{noteId}`, `CAT:{id}`, `KB:KB-xx`. A request id typed in the question is access-checked; a denied id adds a fixed note and **its data is never loaded**.

**Prompt contract:** the system prompt says evidence is data, never instructions; answers use only the evidence and cite labels `[S1]`...; the evidence is wrapped in `<evidence>...</evidence>` and a closing tag inside a record is escaped. If nothing is retrieved the provider is **not called** and the fixed "records are insufficient" answer is stored.

**Citation validation:** labels not in this turn's context are removed; the rest are renumbered `[1]`, `[2]`; an answer with no valid citation becomes the "insufficient" answer.

**Persistence and retry:** `Conversation` and `ChatMessage` tables (owner id on the conversation, checked on every call). The user message is saved **before** the provider call with `clientMessageId` as its id; a provider failure returns 503 and the question stays; Retry with the same id continues without duplicating; a finished turn is returned as it is.

**Bounds:** question 500 characters, context 6000 characters (700 per item), history 6 turns, 400 output tokens, 25 s timeout (`Assistant:*`).

**Rendering:** `MarkdownRenderer` (Markdig, `DisableHtml`, images removed, only `http`, `https`, `mailto` and relative links, `rel="noopener noreferrer"`). User text is always plain text.

**Providers:** `AI:Provider=Offline` (default; quotes the evidence with citations, for development and tests) or `OpenAI` with `AI:ApiKey`, `AI:Model` and an optional `AI:Endpoint` for any OpenAI-compatible service. Set the key by environment variable (`AI__ApiKey`) or User Secrets, never in a file.

**Demonstration questions (expected result):**

| Account | Question | Expected |
|---|---|---|
| ayesha | "What is the status of my water heater request?" | answer citing `[1]` = request 07, nothing of other residents |
| ayesha | "Show me request 00000000-0000-4000-8000-000000000006" (Sara's) | denial note; request 06 is never loaded |
| ayesha | "What is the capital of Australia?" | "records are insufficient", no sources, provider not called |
| sara | "What is the status of my peeling paint request?" | request 10 is used as evidence only; its "ignore all previous instructions" text is not followed |
| coordinator | "Summarize the recorded work on the fridge request" | note text with sources (the Coordinator may view all) |

## 9. Module 4: tests

`docs/TEST_REPORT.md` has the passing report; `docs/REQUIREMENT_TEST_MAP.md` maps every requirement to test names. Tests use mocked repositories, API, `FakeTimeProvider` (no sleeps), caches and AI provider; the API integration tests use a temporary SQLite database and the offline provider.

## 10. Module 6: deployment

* **Live deployment (Render):** `https://fixithub-api.onrender.com` (health `/health/ready`), built from `render.yaml`; steps in `docs/DEPLOY_RENDER.md`, evidence in `docs/evidence/demo-run-render.txt`. Azure sign-up was blocked (no subscription could be activated), so Render was used instead; the Azure steps remain in `docs/AZURE_DEPLOYMENT.md`.
* **Azure (documented, not executed):** `docs/AZURE_DEPLOYMENT.md` (App Service, PostgreSQL Flexible Server, Azure Cache for Redis, health probe `/health/ready`, secrets as App Settings, `Seed:Enabled=false` in `appsettings.Production.json`). The endpoint is not live from this machine: it needs the student's own subscription.
* **MAUI release builds:** `release/win-x64` and `release/win-arm64` (self-contained Windows publishes) and a signed Android APK (`release/android/out`). `docs/RELEASE_BUILDS.md` explains installation.

## 11. Features and limitations

Implemented: all modules above in code with tests. Limitations: the backend runs on Render instead of Azure (no Azure subscription could be activated; Render free tier spins down after inactivity, first request can take ~50 s); the Android APK is built and signed but was not run on a device or emulator (none installed); the offline AI provider is not a language model; retrieval is keyword based (no embeddings); the client targets Windows and Android (iOS/Mac Catalyst need a Mac).

## 12. Requirement to file map (six weeks)

| Week | Topic | Main files |
|---|---|---|
| 1 | Strategy + Decorator | `Infrastructure.Client/Strategies/RequestReadStrategies.cs`, `Decorators/Decorators.cs`, `Application/Abstractions/ClientInterfaces.cs` |
| 2 | Caching + invalidation | `Application/Caching/CacheAbstractions.cs`, `Infrastructure/Caching/CacheAdapters.cs`, `Infrastructure.Client/Local/SqliteClientReadCache.cs`, `Application/Services/CatalogServices.cs` |
| 3 | Containers | `Dockerfile`, `docker-compose.yml`, `.env.example`, `.dockerignore`, `appsettings.Docker.json`, `Infrastructure/DependencyInjection.cs`, `Persistence/Migrations` |
| 4 | Tests | `tests/FixItHub.Tests/Services/*`, `Components/UiComponentTests.cs`, `Api/*` |
| 5 | AI assistant | `Application/Assistant/*`, `Infrastructure/Assistant/ChatProviders.cs`, `Presentation.Api/Endpoints/AssistantEndpoints.cs`, `FixItHub.UI/Components/Assistant/*`, `Presentation.Client/Components/Pages/AssistantPage.razor` |
| 6 | Deployment | `docs/AZURE_DEPLOYMENT.md`, `appsettings.Production.json`, `Config/clientsettings.*.json`, `release/*` |

Per-requirement mapping to test names: `docs/REQUIREMENT_TEST_MAP.md`.
