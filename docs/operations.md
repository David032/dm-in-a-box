# Operations, backup, and recovery

## Access and configuration

The default `docker-compose.yml` runs the .NET application, PostgreSQL and Ollama. Its campaign worker is enabled by default; set `CAMPAIGN_WORKER_ENABLED=false` in `.env` to disable it. On a fresh installation Compose creates the project-scoped PostgreSQL volume and the application initialises the database. Follow the [setup instructions](../README.md#run-locally). Compose requires `APP_USERNAME`, `APP_PASSWORD`, and `DATABASE_PASSWORD` from an untracked `.env` file. The application rejects an empty or shorter-than-16-character player password. Do not commit `.env` or use the example placeholders as production credentials.

The web listener is published on `127.0.0.1:8080`; PostgreSQL and Ollama are not published to the host. For remote access, place the application behind an authenticated TLS reverse proxy, keep the database and model endpoints private, and use strong credentials. This release intentionally supports one player and one campaign per database.

Set `OLLAMA_BASE_URL` and `OLLAMA_MODEL` in `.env` to select the model service endpoint and model. The default Compose endpoint is the local `ollama` service, and the default model is `gemma4:e2b` ([Ollama library](https://ollama.com/library/gemma4:e2b)). The `ollama-pull` Compose service waits for Ollama to be healthy and pulls `OLLAMA_MODEL` on every `docker compose up`; the app starts only after it completes successfully (check `docker compose logs ollama-pull`). With an external `OLLAMA_BASE_URL`, pull the model on that server too; the default Compose file still starts and provisions its bundled Ollama. If the model is missing, the failed forum action states that the model is not available in Ollama and how to pull it.

The Java Spring AI Ollama client uses `OLLAMA_CONNECT_TIMEOUT` (default `5s`) and `OLLAMA_READ_TIMEOUT` (default `5m`). Transient model requests have one automatic retry; the action remains retryable through the forum if it still fails. Set `DM_AI_LOGGING_ENABLED=true` to enable metadata-only logging. It is disabled by default. Do not enable verbose AI or HTTP wire logging: it may expose campaign data.

Inspect startup and processing errors with `docker compose logs app`; database and Ollama logs are available by service name. The .NET app applies schema checks and migrations at startup. Do not run multiple application replicas: startup recovery requeues transient `PROCESSING` actions for this single-instance deployment.

The preserved Java deployment is `docker-compose.java.yml`. Both files use the same project-scoped database volume when started from the same directory and project name. If upgrading an existing Java campaign, stop Java and take and verify a backup first. Never run Java and .NET workers concurrently against the same campaign: there is no automatic cross-worker fencing. Use the same original `-p` and environment when accessing an existing deployment.

For isolated evaluation, the older `dotnet/compose.yml` remains available with `docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml --profile bundled up --build -d`. It binds `127.0.0.1:8081`, has separate volumes and enables the worker by default. For an external endpoint, set `OLLAMA_BASE_URL`, provision the model there, and omit the bundled profile. Do not use it to process the same campaign concurrently.

The .NET HTTP timeout settings accept milliseconds (with `ms` or no suffix), `s`, `m`, `h`, `d`, or ISO-8601 durations, from 1 to 2,147,483,647 milliseconds. Smaller or larger values fail at startup rather than being silently changed.

The .NET client retries one transient model request, including timeouts, connection failures and HTTP 408, 429 or 5xx responses. It does not retry missing-model errors or caller cancellation. Tool execution remains controlled by the durable journal.

Both Compose configurations hard-code their application database URL to the internal `db` service without JDBC parameters; overriding `DATABASE_URL` in `.env` does not change it. For a separately configured external database, the .NET host accepts JDBC `sslmode` values `disable`, `allow`, `prefer`, `require`, `verify-ca`, and `verify-full`; other or repeated parameters are rejected. Java and .NET trust stores can differ and real-server TLS validation has not been verified. Do not use an external database for cutover until its configuration and certificate verification have been tested.

The migration foundation recognises the original Flyway V1/V2 history without modifying it, and creates a separate history on empty databases. It rejects unknown or incomplete histories. Before any eventual upgrade, stop Java and take a verified backup; never run both workers against the same campaign. A new database created by the .NET foundation is not Flyway-managed, so do not start Java against it; restore a compatible backup for rollback instead.

## Backup

Stop the application first to prevent new actions while you back up. Use its original project name if explicitly configured:

```powershell
docker compose stop app
docker compose exec -T db pg_dump -U campaign -d campaign -f /tmp/campaign.sql
docker compose cp db:/tmp/campaign.sql .\campaign.sql
```

For an existing Java deployment, use `docker compose -f docker-compose.java.yml` instead of `docker compose`. Keep the backup outside the repository and protect it as campaign data. Optionally back up the Ollama volume separately if avoiding a model re-download matters; it is not required to restore campaign history. Verify a backup by restoring it to a separate database and checking the campaign, action statuses and journal.

## Restore

To restore a .NET backup, use the original project name if explicitly configured. This replaces the database and loses changes made after the backup:

1. Stop all apps using the campaign so no action is being written: `docker compose stop app`.
2. Verify the backup in a separate database, then copy it into the database container: `docker compose cp .\campaign.sql db:/tmp/campaign.sql`.
3. Recreate the database from that dump:

   ```powershell
   docker compose exec -T db dropdb -U campaign --if-exists campaign
   docker compose exec -T db createdb -U campaign -O campaign campaign
   docker compose exec -T db psql -U campaign -d campaign -v ON_ERROR_STOP=1 -f /tmp/campaign.sql
   ```

4. Start the application again: `docker compose start app`.
5. Sign in and confirm the character sheet and most recent forum entries are present.

Never use `docker compose down -v` unless you intend to delete that project's database and downloaded model volumes.

### Returning to Java

Stop the .NET app with `docker compose stop app`, and stop any other worker using the campaign; leave the database running for backup and restore. Do **not** start Java against a database created by .NET: its migration history is not Flyway-managed. To return to an earlier Java campaign, first preserve the current .NET database in a verified backup, then restore a verified pre-upgrade Java backup using the restore steps above with the original project name. Restoring replaces the current database and loses later .NET changes. Start Java with `docker compose -f docker-compose.java.yml up --build -d`.

If there is no Java backup and a fresh Java campaign is acceptable, keep the .NET volume and backup intact and start a separate empty Java project with `docker compose -p dm-java-rollback -f docker-compose.java.yml up --build -d` after stopping .NET. It creates a new database; .NET campaign changes are not transferred. Do not start both workers against the same campaign.

### Experimental .NET database

The experimental Compose file uses a different database volume. Stop its app before backing up, and keep the dump outside the repository:

```powershell
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml stop app
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db pg_dump -U campaign -d campaign -f /tmp/dotnet-campaign.sql
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml cp db:/tmp/dotnet-campaign.sql .\dotnet-campaign.sql
```

To restore that experimental database, first stop its app and confirm the backup is the one you intend to restore. The following replaces the current experimental database and discards changes made since the backup:

```powershell
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml cp .\dotnet-campaign.sql db:/tmp/dotnet-campaign.sql
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db dropdb -U campaign --if-exists campaign
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db createdb -U campaign -O campaign campaign
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db psql -U campaign -d campaign -v ON_ERROR_STOP=1 -f /tmp/dotnet-campaign.sql
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml start app
```

Sign in and check the character, recent posts and correction audit. A backup from a .NET-created database is not a Java rollback backup.

### Upgrading an existing Java campaign

Stop Java and take a backup before changing applications. Verify the backup by restoring it to a separate database and checking the campaign, posts, action statuses and journal. Finish pending, failed or interrupted Java actions in Java before trying an upgrade, particularly actions whose legacy journal cannot be replayed safely. Never start the Java and .NET workers against the same database. If rollback is necessary, stop .NET and restore the verified pre-upgrade Java backup before starting Java; restoring loses changes made after that backup.

For an **isolated rehearsal**, leave Java stopped and restore the verified Java SQL dump into the experimental Compose database. Stop any running experimental app first. This replaces any data already in that experimental database:

```powershell
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml stop app
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml up -d --wait db
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml cp .\campaign.sql db:/tmp/java-backup.sql
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db dropdb -U campaign --if-exists campaign
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db createdb -U campaign -O campaign campaign
docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml exec -T db psql -U campaign -d campaign -v ON_ERROR_STOP=1 -f /tmp/java-backup.sql
```

Set `CAMPAIGN_WORKER_ENABLED=false` in `.env`, start the isolated Compose app as described above, and check its character sheet, history, action statuses and journal before trying any processing. The original Java volume and verified backup must remain untouched.

## Action failure and recovery

Every accepted post is durable and ordered. A failed action remains visible and blocks later actions. After resolving the reported local issue, use **Retry this action** on that post. Retrying preserves its journaled dice and rules results. The application also requeues actions left `PROCESSING` by an application restart; completed campaign effects and the final reply are committed in one database transaction, so recovery cannot apply a committed turn twice.

If a post remains failed, check application logs, confirm the Ollama service and selected model are reachable, and retry. A correction is also an ordered action and appears in the correction audit only after it has completed. Back up the database before manual database repair. Restoring a backup intentionally discards later posts and state changes.

The DM reconstructs recent conversation from completed earlier player posts in this campaign. It takes at most eight turns, in sequence order, with at most 2,000 characters per message and 8,000 characters in total; older turns are omitted when the budget is exhausted. The durable forum history is not changed. Pending and failed posts, tool journal entries, and later actions are excluded. Both player and DM text are treated as untrusted context.

The Spring AI tool loop exposes only bounded dice and local rules search. It allows up to four calls of each and six model rounds per action. Model decisions are saved privately before tool execution; retries replay them and reuse journaled outcomes. An unfinished action with a dice result produced by the pre-migration client cannot safely be replayed by the new tool loop: it fails visibly. To finish it, back up the database, run the previous application version, retry and complete that action, then upgrade again. Do not delete its journal or reroll it.

The existing campaign facts are not a replacement for the world-continuity design in #12 and #13. Provenance-aware long-term memory and DM-only world secrets are not yet implemented. Generated data is not written to a human-authored world repository. Model output may disclose any information included in its prompt; do not put secrets in campaign facts.

CI runs the PostgreSQL integration suite separately from a real Ollama job. The latter starts `ollama/ollama:0.40.16`, downloads `gemma4:e2b`, and has a 45-minute job timeout and a ten-minute model read timeout. It requires sufficient disk and memory for the model. The real-model test requires an actual rules lookup, a journaled dice call, a valid structured response, and a completed action; nondeterministic failure is reported rather than skipped. A passing run demonstrates that one check succeeded, not that every generated turn is reliable.

On 2026-12-01, [CI playtest 46659543418](https://github.com/David032/dm-in-a-box/actions/runs/46659543418) completed an attack turn with the default model, invoking both tools and returning parseable structured output. This single synthetic turn did not establish general model reliability or assess narrative quality. A model may omit a needed tool or return invalid JSON; the latter fails the action visibly. The model tag is not pinned to a digest and its behavior or resource requirements can change.

## Scope and limitations

The DM can request bounded dice rolls and propose constrained hit-point, inventory, encounter, and campaign-fact changes. The server validates these operations; the model cannot execute arbitrary tools or access another campaign. Rules search is local and lexical, not a complete rules adjudicator. The SRD is a subset of the full 2024 rulebooks. The player should review uncertain rulings and can submit explicit corrections.
