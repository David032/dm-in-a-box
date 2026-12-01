# Operations, backup, and recovery

## Access and configuration

`docker compose up --build -d` starts the web application, PostgreSQL, and Ollama. Compose requires `APP_USERNAME`, `APP_PASSWORD`, and `DATABASE_PASSWORD` from an untracked `.env` file. The application rejects an empty or shorter-than-16-character player password. Do not commit `.env` or use the example placeholders as production credentials.

The web listener is published on `127.0.0.1:8080`; PostgreSQL and Ollama are not published to the host. For remote access, place the application behind an authenticated TLS reverse proxy, keep the database and model endpoints private, and use strong credentials. This release intentionally supports one player and one campaign per database.

Set `OLLAMA_BASE_URL` and `OLLAMA_MODEL` in `.env` to select the model service endpoint and model. The default Compose endpoint is the local `ollama` service, and the default model is `gemma4:e2b` ([Ollama library](https://ollama.com/library/gemma4:e2b)). Pull the configured model with `docker compose exec ollama ollama pull <model>`. Model availability is not required for application startup, but player actions will fail visibly until Ollama is reachable.

The Spring AI Ollama client uses `OLLAMA_CONNECT_TIMEOUT` (default `5s`) and `OLLAMA_READ_TIMEOUT` (default `5m`). These are Spring Boot HTTP client timeouts. Set `DM_AI_LOGGING_ENABLED=true` to enable the DM metadata advisor at INFO level; it records request duration and failure class, not prompts, responses, memories, or tool payloads. It is disabled by default. Do not enable verbose Spring AI or HTTP wire logging in production: those loggers may expose campaign data.

Inspect startup and processing errors with `docker compose logs app`; database and Ollama logs are available by service name. PostgreSQL schema changes are applied at startup by Flyway. Do not run multiple application replicas: startup recovery requeues transient `PROCESSING` actions for this single-instance deployment.

## Backup

Create a consistent SQL backup through the running database container:

```powershell
docker compose exec -T db pg_dump -U campaign -d campaign -f /tmp/campaign.sql
docker compose cp db:/tmp/campaign.sql .\campaign.sql
```

Keep the backup outside the repository and protect it as campaign data. Optionally back up the Ollama volume separately if avoiding a model re-download matters; it is not required to restore campaign history.

## Restore

1. Stop the application so no action is being written: `docker compose stop app`.
2. Copy the backup into the database container: `docker compose cp .\campaign.sql db:/tmp/campaign.sql`.
3. Recreate the database from that dump:

   ```powershell
   docker compose exec -T db dropdb -U campaign --if-exists campaign
   docker compose exec -T db createdb -U campaign -O campaign campaign
   docker compose exec -T db psql -U campaign -d campaign -f /tmp/campaign.sql
   ```

4. Start the application again: `docker compose start app`.
5. Sign in and confirm the character sheet and most recent forum entries are present.

Never use `docker compose down -v` unless you intend to delete the database and downloaded model volumes.

## Action failure and recovery

Every accepted post is durable and ordered. A failed action remains visible and blocks later actions. After resolving the reported local issue, use **Retry this action** on that post. Retrying preserves its journaled dice and rules results. The application also requeues actions left `PROCESSING` by an application restart; completed campaign effects and the final reply are committed in one database transaction, so recovery cannot apply a committed turn twice.

If a post remains failed, check application logs, confirm the Ollama service and selected model are reachable, and retry. A correction is also an ordered action and appears in the correction audit only after it has completed. Back up the database before manual database repair. Restoring a backup intentionally discards later posts and state changes.

The DM reconstructs recent conversation from completed earlier player posts in this campaign. It takes at most eight turns, in sequence order, with at most 2,000 characters per message and 8,000 characters in total; older turns are omitted when the budget is exhausted. The durable forum history is not changed. Pending and failed posts, tool journal entries, and later actions are excluded. Both player and DM text are treated as untrusted context.

## Scope and limitations

The DM can request bounded dice rolls and propose constrained hit-point, inventory, encounter, and campaign-fact changes. The server validates these operations; the model cannot execute arbitrary tools or access another campaign. Rules search is local and lexical, not a complete rules adjudicator. The SRD is a subset of the full 2024 rulebooks. The player should review uncertain rulings and can submit explicit corrections.
