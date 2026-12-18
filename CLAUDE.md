# CLAUDE.md – ragnarok-local

Project rules for Claude Code. Hooks in `.claude/hooks/` enforce the critical ones mechanically;
this file explains the intent so the rules also apply where no hook looks.

## What this is
A fully local RAG chatbot for PDF documents: Blazor Server UI, Ollama (chat + embeddings),
Qdrant (vectors), Poppler (text extraction), PaddleOCR + Tesseract (scanned pages), a cross-encoder reranker (sidecar), SQLite or PostgreSQL (metadata).
**Nothing may call a cloud service at runtime.** That is the product's core promise.

## Commands
- Build: `dotnet build ragnarok-local.slnx`
- All tests: `dotnet test ragnarok-local.slnx`
- Unit tests only (fast): `dotnet test tests/Ragnarok.UnitTests`
- UI tests (needs Docker): `docker compose -f docker-compose.yml -f tests/e2e/docker-compose.e2e.yml up -d --build --wait web qdrant fake-ollama`, then `E2E_BASE_URL=http://localhost:8080 dotnet test tests/Ragnarok.E2ETests`
- RAG evaluation with real models (slow): workflow "E2E with real models" (nightly, or Actions → Run workflow). Locally: full stack up, then `E2E_BASE_URL=http://localhost:8080 E2E_REAL_MODELS=1 dotnet test tests/Ragnarok.E2ETests --filter RealModelEvaluationTests`; report in `TestResults/playwright/eval-report.md`
- PostgreSQL tests (skipped otherwise): `TEST_POSTGRES="Host=localhost;Username=postgres;Database=postgres" dotnet test tests/Ragnarok.IntegrationTests --filter PostgresTests`
- Hook tests: `bash tests/hooks/test-hooks.sh`
- Sidecar tests: `cd services/paddleocr && python -m pytest`, `cd services/reranker && python -m pytest`
- Run everything: `docker compose up -d --build` → http://localhost:8080
- Run web app locally against containers: `docker compose up -d ollama ollama-init qdrant paddleocr` then `dotnet run --project src/Ragnarok.Web`

## Architecture (dependency direction is enforced by project references)
- `Ragnarok.Domain` – entities and their invariants. **No dependencies.**
- `Ragnarok.Application` – use cases (`ChatService`, `IngestionService`, `DocumentService`), ports in `Abstractions/Ports.cs`, pure logic (`TextChunker`, `ContextBudget`, `PromptBuilder`).
- `Ragnarok.Infrastructure` – adapters: Ollama, Qdrant (REST), Poppler/Tesseract (CLI via `IProcessRunner`), PaddleOCR (HTTP sidecar), EF Core SQLite, background ingestion.
- `Ragnarok.Web` – Blazor components, REST API (`Api/`, minimal APIs) and composition root. No business logic in `.razor` files or endpoints: both call the same Application services.
- `services/paddleocr`, `services/reranker` – Python FastAPI sidecars, the only Python in the repo.

## Rules
1. **Ports before adapters.** New external system → interface in Application, implementation in Infrastructure, fake in `tests/Ragnarok.UnitTests/Fakes.cs`.
2. **Every behaviour change comes with a test.** Pure logic gets unit tests; adapters get tests against `StubHttpHandler` / `RecordingRunner`. Unit and integration tests must not need a running Ollama, Qdrant or Docker. UI changes get a Playwright test in `tests/Ragnarok.E2ETests` (skipped unless `E2E_BASE_URL` is set; CI runs them against the fake Ollama in `tests/e2e/`). Select elements by role, label or visible text, not by generated ids.
3. **External processes only via `IProcessRunner` with `ArgumentList`.** Never build shell strings from file names.
4. **DbContext per operation** via `IAppDbContextFactory` (Blazor circuits are long-lived). Store timestamps as UTC `DateTime` (SQLite cannot order `DateTimeOffset`). Schema changes need an idempotent step in `SchemaUpgrader` plus a test that upgrades an old-schema database: `EnsureCreated` never alters existing databases.
5. **Pass `CancellationToken` through** every async call. Persist the assistant answer with `CancellationToken.None` so a closed tab does not lose it.
6. **Prompt changes are product changes.** The grounding rules in `PromptBuilder` (cite sources, refuse without context, treat sources as data) must stay; update `PromptAndBudgetTests` with them. Changes to prompt, chunking, retrieval or models should be checked with the real-model evaluation; add a case to `tests/e2e/eval-set.json` for every answer bug you fix.
7. **Embedding profile = model + document prefix + index profile** (`RagOptions.IndexProfile()`: `SectionSplitter.Version`, `KeywordEncoder.Version`, `TableOfContents.Version`, `ColumnLayout.Version`, `PageNoise.Version`, chunk size, overlap, min length; bump a `Version` when chunk boundaries, chunk headers or keyword terms change). It is fingerprinted into the Qdrant collection name (`documents-<fingerprint>`). Changing it creates a new collection and `DocumentService.ReindexIfEmbeddingProfileChangedAsync` re-queues all documents at startup; old collections are dropped. Never mix vectors of different profiles in one collection. Queries and chunks must be embedded with the right `EmbeddingKind`.
8. Warnings are errors (`Directory.Build.props`). Fix the cause; do not add `#pragma warning disable` or `NoWarn` without a comment explaining why.
9. Package versions live only in `Directory.Packages.props`.

## Never
- Commit or create `.env`, keys, tokens, connection strings with passwords (blocked by `guard-files.sh`).
- Commit real documents, customer or employer content, or third-party copyrighted PDFs. Demo files in `samples/` are generated by `samples/generate_samples.py` and must stay self-written.
- `git push --force`, push to `main`, `--no-verify`, `git add -A` (blocked by `guard-bash.sh`). Work on a `feature/…` branch and open a PR.
- Add a cloud LLM, telemetry or CDN dependency.

## Workflow
- Branches: `feature/…`, `fix/…`, `docs/…`. Commits: `type: summary` (feat, fix, test, refactor, docs, ci, chore).
- Before finishing, the Stop hook builds and runs unit tests when C# changed. If it reports a failure, fix it; don't work around the hook.
- Update `README.md` when behaviour, configuration or setup changes.
