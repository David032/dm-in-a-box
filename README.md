# DM in a Box

A self-hosted, private forum for one player and one AI Dungeon Master. The application, campaign data, action queue, and rules corpus are independent of Minerva and stored locally.

## Run locally

The default Compose file runs the .NET application. The previous Java configuration is preserved as `docker-compose.java.yml`.

1. Install Docker Desktop with Compose support.
2. Copy `.env.example` to `.env`; set a unique `APP_PASSWORD` of at least 16 characters and a separate `DATABASE_PASSWORD`.
3. Start the services:

   ```sh
   docker compose up --build -d
   ```

   The default model is `gemma4:e2b` from the [Ollama Gemma 4 library](https://ollama.com/library/gemma4:e2b). The one-shot `ollama-pull` Compose service downloads `OLLAMA_MODEL` automatically and the app starts only after it succeeds, so the first `up` can take several minutes. Change `OLLAMA_MODEL` in `.env` to use another Ollama-compatible model. If you point `OLLAMA_BASE_URL` at an external Ollama, pull the model there yourself.
4. Open [http://localhost:8080](http://localhost:8080), sign in with `APP_USERNAME` and `APP_PASSWORD`, and follow the character setup form.

The web port is bound to loopback only. The Ollama model download may require several gigabytes of disk space. The campaign worker is enabled by default; set `CAMPAIGN_WORKER_ENABLED=false` in `.env` to pause processing.

For an existing Java campaign, stop Java and take and verify a backup before upgrading. Java and .NET workers are not automatically fenced and must never run concurrently against the same campaign. See [operations and recovery](docs/operations.md) for migration and Java rollback.

## What it does

- One authenticated player, one campaign, one chronological forum, and a visible character sheet.
- Ordered, idempotent player actions with pending, processing, completed, and failed states.
- PostgreSQL-backed action recovery and journaled rules/dice outcomes; a completed action commits its narrative and game-state changes together.
- Campaign-scoped Ollama context, restricted journaled dice and local SRD tools, and an auditable player correction flow.
- Polling updates action state without discarding text in open forms.

This is a constrained first release, not a complete D&D rules engine. See [operations and recovery](docs/operations.md) and [SRD provenance and limitations](docs/srd.md).

## Development

Requires Java 21 and Maven 3.9+. Run unit tests with `mvn test`. PostgreSQL integration tests are tagged `*IT` and are intentionally run in CI only with `mvn -Pintegration verify`; they use Testcontainers. CI separately provisions Ollama and runs the real-model check with `mvn -Preal-model verify`; do not run integration tests locally.

The default .NET container is built from the repository root with `docker compose build`. The Java container remains available with `docker compose -f docker-compose.java.yml build`. All new Java APIs and services include Javadoc. The CI workflow runs unit tests and PostgreSQL integration tests in separate jobs.

### .NET application


The `dotnet` solution uses .NET 11, Microsoft Agent Framework 1.28.0, Microsoft.Extensions.AI 10.11.0, OllamaSharp 5.5.2 and Npgsql 11.0.0. Run its unit tests locally with:

```sh
dotnet test dotnet/DmInABox.sln --filter 'Category!=RealModel&Category!=Postgres&Category!=Migration'
```

PostgreSQL and real-model checks run only in CI. The application uses manual tool invocation with automatic agent invocation disabled; it records each model decision before executing a validated dice or SRD tool and reuses committed results. CI exercises the tools against Ollama and PostgreSQL.

The Razor Pages host includes sign-in, campaign setup, the forum, corrections and status polling. Its database configuration accepts the existing JDBC URL, separate credentials and the `sslmode` parameter; other JDBC URL parameters are rejected rather than silently ignored.

The action queue supports ordered submissions, retry and recovery, atomic narrative/effect commits, and correction audit. The standalone .NET host disables its worker by default; the container and default Compose deployment enable it.

An additional isolated Compose deployment is available with `docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml --profile bundled up --build -d`. It listens on `127.0.0.1:8081` and uses separate volumes. Use it for evaluation, not against the same live campaign. For an external Ollama endpoint, set `OLLAMA_BASE_URL`, provision the configured model there, and omit `--profile bundled`.
