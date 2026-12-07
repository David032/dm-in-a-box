# DM in a Box

A self-hosted, private forum for one player and one AI Dungeon Master. The application, campaign data, action queue, and rules corpus are independent of Minerva and stored locally.

## Run locally

1. Install Docker Desktop with Compose support.
2. Copy `.env.example` to `.env`; set a unique `APP_PASSWORD` of at least 16 characters and a separate `DATABASE_PASSWORD`.
3. Start the services:

   ```sh
   docker compose up --build -d
   ```

   The default model is `gemma4:e2b` from the [Ollama Gemma 4 library](https://ollama.com/library/gemma4:e2b). The one-shot `ollama-pull` Compose service downloads `OLLAMA_MODEL` automatically and the app starts only after it succeeds, so the first `up` can take several minutes. Change `OLLAMA_MODEL` in `.env` to use another Ollama-compatible model. If you point `OLLAMA_BASE_URL` at an external Ollama, pull the model there yourself.
4. Open [http://localhost:8080](http://localhost:8080), sign in with `APP_USERNAME` and `APP_PASSWORD`, and follow the character setup form.

The web port is bound to loopback only. The Ollama model download may require several gigabytes of disk space. The first action is processed after the configured model is available. If model service startup or a request fails, the action is marked failed in the forum and can be retried after service is restored.

## What it does

- One authenticated player, one campaign, one chronological forum, and a visible character sheet.
- Ordered, idempotent player actions with pending, processing, completed, and failed states.
- PostgreSQL-backed action recovery and journaled rules/dice outcomes; a completed action commits its narrative and game-state changes together.
- Campaign-scoped Spring AI Ollama context, restricted journaled dice and local SRD tools, and an auditable player correction flow.
- Polling updates action state without discarding text in open forms.

This is a constrained first release, not a complete D&D rules engine. See [operations and recovery](docs/operations.md) and [SRD provenance and limitations](docs/srd.md).

## Development

Requires Java 21 and Maven 3.9+. Run unit tests with `mvn test`. PostgreSQL integration tests are tagged `*IT` and are intentionally run in CI only with `mvn -Pintegration verify`; they use Testcontainers. CI separately provisions Ollama and runs the real-model check with `mvn -Preal-model verify`; do not run integration tests locally.

The runnable container is built from the repository root with `docker compose build`. All new Java APIs and services include Javadoc. The CI workflow runs unit tests and PostgreSQL integration tests in separate jobs.

### .NET rebuild

The `dotnet` solution is an **experimental rebuild**, not a replacement for the Java application. The existing Compose deployment remains unchanged. It uses .NET 11, Microsoft Agent Framework 1.28.0, Microsoft.Extensions.AI 10.11.0, OllamaSharp 5.5.2 and Npgsql 11.0.0. Run its unit tests locally with:

```sh
dotnet test dotnet/DmInABox.sln --filter 'Category!=RealModel&Category!=Postgres&Category!=Migration'
```

PostgreSQL and real-model checks run only in CI. The rebuild uses manual tool invocation with automatic agent invocation disabled; it records each model decision before executing a validated dice or SRD tool and reuses committed results. CI exercises the tools against Ollama and PostgreSQL. Deployment, cutover, rollback and full application parity remain incomplete; do not point the rebuild at a live campaign.

The experimental Razor Pages host includes sign-in, campaign setup, the forum, corrections and status polling. Its database configuration accepts the existing JDBC URL, separate credentials and the `sslmode` parameter; other JDBC URL parameters are rejected rather than silently ignored.

The experimental action queue supports ordered submissions, retry and recovery, atomic narrative/effect commits, and correction audit. The .NET worker is disabled by default while the rebuild is incomplete. Do not enable it against a live campaign.

An experimental, isolated Compose deployment is available with `docker compose --env-file .env -f dotnet/compose.yml --profile bundled up --build -d`. It listens on `127.0.0.1:8081` and uses separate volumes. The worker remains disabled by default; this is not a supported upgrade path and must not be used with a live campaign. For an external Ollama endpoint, set `OLLAMA_BASE_URL`, provision the configured model there, and omit `--profile bundled`.
