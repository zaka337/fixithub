# FixItHub: progress log

Extends the original version of the app.
Brief: the course project brief. Updated after every work block.

## Status

| Module | Marks | Status |
|---|---|---|
| 1. Strategy and Decorator (client reads) | 15 | **done**: code, UI wiring, 15 tests |
| 2. Caching and invalidation (IMemoryCache, Redis, SQLite client cache) | 15 | **done**: code, diagnostics endpoint, 13 tests |
| 3. Docker and Compose (API, PostgreSQL, Redis, HTTPS) | 15 | **done and run**: `docker compose up --build` started PostgreSQL 17, Redis 7 and the API, all healthy; HTTPS on 8443 answered `/health/ready` with certificate validation on; the six demo questions ran against it (`docs/evidence/demo-run-docker.txt`); stopping Redis made the API fall back to the database and it recovered after restart (`docs/evidence/redis-fallback-docker.txt`); data survived `docker compose down` / `up` (named volume) |
| 4. Automated tests (xUnit/Moq >= 12, bUnit >= 6) | 15 | **done**: 137 passing (39 Moq service tests, 11 bUnit, 12 new API tests, 75 earlier) |
| 5. Grounded AI assistant (RAG, citations, history) | 25 | **done**; the six demo questions were also run against the real OpenAI provider (gpt-4o-mini), output in `docs/evidence/demo-run-openai.txt`. Running it showed the "insufficient" rule was too strict (the model refused the KB-04 leak question), so the system prompt rule 3 was loosened; all six now pass |
| 6. Deployment and packaging (Azure, MAUI release builds) | 15 | Backend **deployed on Render** (https://fixithub-api.onrender.com: PostgreSQL + Redis + HTTPS + `/health/ready`, six demo questions run live, see `docs/evidence/demo-run-render.txt`) because an Azure subscription could not be activated; Azure steps documented, not executed. MAUI: two Windows release builds (x64, arm64) and a signed Android APK (built, `apksigner` verified, not run on a device: no emulator installed) |

## Decisions

- Backend database moved from SQL Server to PostgreSQL (Npgsql); migration `InitialPostgres` regenerated. Automated tests use SQLite.
- AI provider is behind `IChatCompletionProvider`: `OpenAI` (any OpenAI-compatible endpoint, key from the environment) and an offline grounded provider for development and tests.
- Shared Razor components live in the `FixItHub.UI` class library so bUnit can test them outside the MAUI host.
- Microsoft 10.0.x packages moved to 10.0.16 (Npgsql needs >= 10.0.15; advisories on older patch versions).

## Known limits (kept honest)

- The Postgres migration was applied to a real PostgreSQL 17 container by the API on startup (seed data present, 11 requests visible after a restart); automated tests use SQLite.
- Azure was not used: no subscription could be activated. The backend is on Render (`docs/DEPLOY_RENDER.md`); Azure commands remain in `docs/AZURE_DEPLOYMENT.md`.
- The container stack was verified with the offline AI provider; the real provider was verified outside Docker (SQLite) because the key must not be stored in a file. Docker Desktop on this machine first failed on stale socket files (see README 3.2 troubleshooting).
- The MAUI desktop client was not launched (only the bUnit tests cover it).
- A NU1903 advisory remains on a transitive package of the MAUI client project.

## Log

- Original version kept as the baseline.
- Server: PostgreSQL, catalogue/summary caches, invalidation, diagnostics, assistant backend, seed data, knowledge base.
- Client: strategies, decorators, read cache, environment settings, assistant and Activity pages, shared UI library.
- Tests: 137 passing. Docs: README.md/README.pdf, TEST_REPORT, REQUIREMENT_TEST_MAP, DEMO_EVIDENCE, AZURE_DEPLOYMENT, RELEASE_BUILDS.
- Live API run (SQLite) produced `docs/evidence/demo-run.txt`.
