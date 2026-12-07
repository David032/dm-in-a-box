# Operations, backup, and recovery

## Access and configuration

The default `docker-compose.yml` runs the experimental .NET application, PostgreSQL and Ollama. It is not a production cutover: its worker is disabled even if `CAMPAIGN_WORKER_ENABLED` is set in `.env`, and its database is a separately named external volume which Compose will not create. Compose also requires `DOTNET_DATABASE_CONFIRMATION` before it will start. Setting it confirms that you have deliberately prepared the .NET database and understand that startup may initialise or migrate it; it does not verify a backup or stop Java. Follow the [setup instructions](../README.md#run-locally). Compose requires `APP_USERNAME`, `APP_PASSWORD`, and `DATABASE_PASSWORD` from an untracked `.env` file. The application rejects an empty or shorter-than-16-character player password. Do not commit `.env` or use the example placeholders as production credentials.

The web listener is published on `127.0.0.1:8080`; PostgreSQL and Ollama are not published to the host. For remote access, place the application behind an authenticated TLS reverse proxy, keep the database and model endpoints private, and use strong credentials. This release intentionally supports one player and one campaign per database.

Set `OLLAMA_BASE_URL` and `OLLAMA_MODEL` in `.env` to select the model service endpoint and model. The default Compose endpoint is the local `ollama` service, and the default model is `gemma4:e2b` ([Ollama library](https://ollama.com/library/gemma4:e2b)). The `ollama-pull` Compose service waits for Ollama to be healthy and pulls `OLLAMA_MODEL` on every `docker compose up`; the app starts only after it completes successfully (check `docker compose logs ollama-pull`). With an external `OLLAMA_BASE_URL`, pull the model on that server. If the model is missing, the failed forum action states that the model is not available in Ollama and how to pull it.

The Java Spring AI Ollama client uses `OLLAMA_CONNECT_TIMEOUT` (default `5s`) and `OLLAMA_READ_TIMEOUT` (default `5m`). Transient model requests have one automatic retry; the action remains retryable through the forum if it still fails. Set `DM_AI_LOGGING_ENABLED=true` to enable metadata-only logging. It is disabled by default. Do not enable verbose AI or HTTP wire logging: it may expose campaign data.

Inspect startup and processing errors with `docker compose logs app`; database and Ollama logs are available by service name. The .NET app applies schema checks and migrations at startup. Do not run multiple application replicas: startup recovery requeues transient `PROCESSING` actions for this single-instance deployment.

The preserved Java deployment is `docker-compose.java.yml`. Use the same Compose project name, directory and environment as the original Java deployment when accessing its containers and volumes; specify the original `-p` if one was used. Never override the default .NET project name to match Java. The default .NET database volume is `dm-in-a-box-net-default-campaign`, separate from the Java project-scoped volume. Do not mount or replace it with the Java volume. The worker must stay disabled for live data: Java and .NET do not fence each other and a fully functional production cutover is not yet safe.

For isolated evaluation only, the older `dotnet/compose.yml` remains available with `docker compose -p dm-in-a-box-dotnet --env-file .env -f dotnet/compose.yml --profile bundled up --build -d`. It binds `127.0.0.1:8081`, has separate volumes and enables the worker by default. For an external endpoint, set `OLLAMA_BASE_URL`, provision the model there, and omit the bundled profile. Never use that worker against a live campaign.

The .NET HTTP timeout settings accept milliseconds (with `ms` or no suffix), `s`, `m`, `h`, `d`, or ISO-8601 durations, from 1 to 2,147,483,647 milliseconds. Smaller or larger values fail at startup rather than being silently changed.

The .NET client retries one transient model request, including timeouts, connection failures and HTTP 408, 429 or 5xx responses. It does not retry missing-model errors or caller cancellation. Tool execution remains controlled by the durable journal.

Both Compose configurations hard-code their application database URL to the internal `db` service without JDBC parameters; overriding `DATABASE_URL` in `.env` does not change it. For a separately configured external database, the .NET host accepts JDBC `sslmode` values `disable`, `allow`, `prefer`, `require`, `verify-ca`, and `verify-full`; other or repeated parameters are rejected. Java and .NET trust stores can differ and real-server TLS validation has not been verified. Do not use an external database for cutover until its configuration and certificate verification have been tested.

The migration foundation recognises the original Flyway V1/V2 history without modifying it, and creates a separate history on empty databases. It rejects unknown or incomplete histories. Before any eventual upgrade, stop Java and take a verified backup; never run both workers against the same campaign. A new database created by the .NET foundation is not Flyway-managed, so do not start Java against it; restore a compatible backup for rollback instead.

## Backup

Stop the Java application first to prevent new actions while you back up. Use its original project name if explicitly configured:

```powershell
docker compose -f docker-compose.java.yml stop app
docker compose -f docker-compose.java.yml exec -T db pg_dump -U campaign -d campaign -f /tmp/campaign.sql
docker compose -f docker-compose.java.yml cp db:/tmp/campaign.sql .\campaign.sql
```

Keep the backup outside the repository and protect it as campaign data. Optionally back up the Ollama volume separately if avoiding a model re-download matters; it is not required to restore campaign history.

## Restore

To restore the Java database, use the original Java project name if explicitly configured:

1. Stop both apps so no action is being written: `docker compose stop app` and `docker compose -f docker-compose.java.yml stop app`.
2. Verify the backup in a separate database, then copy it into the Java database container: `docker compose -f docker-compose.java.yml cp .\campaign.sql db:/tmp/campaign.sql`.
3. Recreate the database from that dump:

   ```powershell
   docker compose -f docker-compose.java.yml exec -T db dropdb -U campaign --if-exists campaign
   docker compose -f docker-compose.java.yml exec -T db createdb -U campaign -O campaign campaign
   docker compose -f docker-compose.java.yml exec -T db psql -U campaign -d campaign -v ON_ERROR_STOP=1 -f /tmp/campaign.sql
   ```

4. Start the Java application again: `docker compose -f docker-compose.java.yml up --build -d`.
5. Sign in and confirm the character sheet and most recent forum entries are present.

Never use `docker compose down -v` unless you intend to delete that project's database and downloaded model volumes.

### Returning to Java

Stop the default .NET deployment with `docker compose stop`, and stop the older isolated deployment too if it was started. Start Java with `docker compose -f docker-compose.java.yml up --build -d`, using its original project name and `.env`. The Java volume was not changed by the default .NET configuration. Any changes made in the separate .NET database are **not** transferred to Java; do not silently discard them. If Java's volume needs recovery, follow the verified-backup restore procedure above. Do not start Java and .NET workers against the same campaign.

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

### Preparing a future Java upgrade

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

Set `CAMPAIGN_WORKER_ENABLED=false` in `.env`, start the experimental Compose app as described above, and check its character sheet, history, action statuses and journal before trying any processing. The original Java volume and verified backup must remain untouched. This rehearsal is not a supported production cutover.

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
