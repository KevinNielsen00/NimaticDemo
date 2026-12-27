# Nimatic automated checks

These six .NET 10 console test projects preserve the MQTT R8.1.9 regression
checks. They use the actual backend/frontend projects and return a non-zero
exit code on failure. They are executable checks, not xUnit/MSTest projects:
Visual Studio Test Explorer and `dotnet test` do not discover them.

## Fast checks (no database or broker)

From the repository root in PowerShell:

```powershell
./tests/Run-Checks.ps1
```

Or run a single project, e.g.
`dotnet run --project tests/Nimatic.Parser.Checks`.

## All checks, with local PostgreSQL and MQTT

The integration suites require a dedicated PostgreSQL server on loopback
port 55432 with control database `nimatic_mqtt_test` and user `nimatic_test`
with permission to create databases. MQTT must be a dedicated test broker on
loopback port 51883 with no other application connected. Do not use a production
broker or publish actual device identifiers.

Set a local-only password in the current PowerShell session:

```powershell
$env:NIMATIC_TEST_DB_PASSWORD = Read-Host "Local test database password"
docker compose -f tests/compose.yaml up -d --wait
./tests/Run-Checks.ps1 -Integration
docker compose -f tests/compose.yaml down
Remove-Item Env:NIMATIC_TEST_DB_PASSWORD
```

If the existing manual test containers already occupy these ports, reuse them
with their existing local-only password instead of running Compose. Stop the
manual preview backend before running the end-to-end suite so it does not
consume test publications.

Every integration suite verifies the named local control database/user,
creates a unique database, and removes only that database when finished.
The control database and its existing rows are not changed. If a process is
forcibly terminated, its uniquely named `nimatic_check_...` database may
remain; only remove a database after confirming that it is an abandoned test.
The integration suites do not read application connection strings or send email.
The test broker permits anonymous access **only for this isolated local test setup**.
Never deploy this Compose file or broker configuration.

| Suite | Coverage |
|---|---|
| Parser | Legacy/new MQTT JSON validation, device identification, optional fields |
| Telemetry | Measurement/state mapping, stale reports, configuration retention |
| Frontend | Blazor component HTML rendering, telemetry display, mocked HTTP |
| Database | Migration from the pre-telemetry schema, actual PostgreSQL JSONB and ingestion, deletion |
| Api | Real HTTP endpoints with synthetic test authentication; scoped access and frontend DTO compatibility |
| EndToEnd | Real Mosquitto, MQTT ingestion, PostgreSQL, JWT login, HTTP and SignalR |

The final browser interaction is a separate manual acceptance test. These
checks do not prove the entire system is production-ready.
