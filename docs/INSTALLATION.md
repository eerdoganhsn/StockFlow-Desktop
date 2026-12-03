# Installation and first run

The desktop client targets Windows x64, Windows 10 build 19041 or later. The installer and ZIP include the .NET runtime. The .NET 10 SDK is needed for source builds and EF development commands.

## Prepare SQL Server

StockFlow Setup installs the client. Choose a supported SQL Server host separately.

- For the portfolio demo, use Docker Desktop with its Linux engine. From the source repository, provide a strong, unique `STOCKFLOW_SQL_ADMIN_PASSWORD` in the current shell and run `docker compose up -d --wait`. The SQL Server 2022 Developer container listens on loopback port 14333 by default. Developer edition is for development and testing. An existing named volume keeps its database and credentials when the container restarts.
- Without Docker, install SQL Server 2022 Express or ask your DBA for a supported SQL Server instance. Arrange an encrypted connection with a trusted server certificate and a separate runtime principal. LocalDB requires a separately mapped restricted principal. The default instance owner's connection resolves to `dbo` and is rejected.

Use SSMS or `sqlcmd` for the database administration steps. Create an empty `StockFlow` database or a separate `StockFlowDemo` database for fictional data. Apply the migration and role scripts to the intended database.

## Install from the installer or ZIP

Run `StockFlow Desktop Setup.exe` for a per-user installation, or extract the complete ZIP and keep its files together. The application folder contains `database/StockFlow.sql` and `database/runtime-role.sql`. As the DBA, run the first script against your target database to apply migrations, then the second to create the restricted database role.

Create a Windows or SQL login through your DBA tool and map it to a database user. Add that user to `StockFlowRuntime` in the target database with `ALTER ROLE StockFlowRuntime ADD MEMBER [YourMappedRuntimeUser]`. Use a verified SQL Server certificate outside isolated development. The local disposable Demo container uses a self-signed certificate, so `TrustServerCertificate=True` is appropriate only for that development connection.

For an empty operational database, set `STOCKFLOW_SQL` to the mapped connection in an administrative shell along with `STOCKFLOW_ADMIN_EMAIL` and a unique `STOCKFLOW_ADMIN_PASSWORD` of at least 12 characters. From the application folder, provision the first account once.

```powershell
$result = Start-Process -FilePath '.\StockFlow.Desktop.exe' -ArgumentList '--bootstrap' -WindowStyle Hidden -Wait -PassThru
if ($result.ExitCode -ne 0) { throw 'StockFlow bootstrap failed. Check the application log.' }
```

For a fresh `StockFlowDemo` database, set `STOCKFLOW_DEMO_PASSWORD` in the current shell and use `--seed-demo` instead of `--bootstrap`. The seeded sign-in accounts are `admin@stockflow.local`, `warehouse@stockflow.local`, `sales@stockflow.local`, `accountant@stockflow.local`, and `viewer@stockflow.local`. Each uses the password chosen for that run.

Launch the application without provisioning variables. Enter the restricted SQL connection string in **Database connection**. The client validates the SQL principal and encrypts the connection for the current Windows user. Then sign in with the StockFlow application account. A runtime connection can also be supplied through `STOCKFLOW_SQL` and overrides the saved profile for that process.

## Build and provision from source

Set `STOCKFLOW_SQL` to an administrator connection for initial migration. An integrated authentication example is:

```powershell
$env:STOCKFLOW_SQL = 'Server=localhost;Database=StockFlow;Integrated Security=True;Encrypt=True'
dotnet tool restore
dotnet ef database update --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Infrastructure
```

Create and map a runtime login using your DBA tools. In the migrated database run `scripts/runtime-role.sql`, then `ALTER ROLE StockFlowRuntime ADD MEMBER [YourMappedRuntimeUser]`. Database passwords belong in your secret store. Set `STOCKFLOW_ADMIN_EMAIL` and `STOCKFLOW_ADMIN_PASSWORD` in your current shell, then provision the first administrator once. Choose 12 or more characters. Use the DBA connection for migration or the mapped runtime account for bootstrap.

```powershell
dotnet run --project src/StockFlow.Desktop -- --bootstrap
```

For normal use, switch `STOCKFLOW_SQL` to the restricted connection. Alternatively clear it before starting the client. StockFlow prompts for the runtime connection on first launch and stores it encrypted for your Windows account. If a saved connection needs replacing, provide a corrected environment connection immediately or remove the encrypted connection file in `%LOCALAPPDATA%\StockFlow\connection.bin` and restart. Logs live under `%LOCALAPPDATA%\StockFlow\Logs` by default.

Connection logs and the encrypted profile default to `%LOCALAPPDATA%\StockFlow`. The optional `STOCKFLOW_DATA_DIR` environment variable selects a separate profile directory for a development or smoke-test launch.

## Backup and restore

Set `STOCKFLOW_SERVER_BACKUP_DIR` to an approved directory on the SQL Server host, such as `C:\SqlBackups\StockFlow` for a Windows server. The SQL Server service account needs access there. The backup UI generates a unique filename, uses `COPY_ONLY, CHECKSUM`, and records the attempt in audit history. **Verify backup** executes `RESTORE VERIFYONLY ... WITH CHECKSUM` for a filename in that directory. Configure `STOCKFLOW_BACKUP_SQL` in the operator launch environment to use an encrypted database login for the same SQL Server and catalog. Give that principal the minimum privileges required for backup and verification. StockFlow continues to use the normal desktop connection for authorization checks and audit records.

Restore from your database administration session. Verify the backup, retain a current backup of the target environment, inspect logical files with `RESTORE FILELISTONLY`, and use `RESTORE DATABASE` with a **new** database name and noncolliding `MOVE` destinations chosen from the server's permitted data directories. Check integrity and the running application on the new database before scheduling any switch. Review users and runtime permissions before reconnecting clients. Use a disposable target for restore testing.
