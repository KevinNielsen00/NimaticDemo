# Nimatic automated checks

These .NET 10 console test projects preserve the MQTT R8.1.9 regression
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
| Frontend | Blazor component HTML rendering, telemetry and dashboard ownership display, dealer/salesperson management states, role-specific HTTP methods/payloads, login routing, admin target filtering, account management list/editor, lifecycle DTOs and versioned API payloads |
| Database | Migration from the pre-telemetry schema, actual PostgreSQL JSONB and ingestion, deletion |
| Ownership | Migration of legacy dealer/customer links, unresolved ownership, salesperson relation, non-destructive account removal, account lifecycle defaults, deactivation data preservation, token-version claim and concurrency |
| Api | Real HTTP endpoints with synthetic test authentication; four-role access, cross-dealer isolation, stale claims, safe assignments and inventory returns, salesperson creation, concurrent email checks, responsibility changes, account management validation and versioning, reciprocal admin deactivation, frontend DTO compatibility, scoped ownership display and legacy/conflicting links |
| EndToEnd | Real Mosquitto, MQTT ingestion, PostgreSQL, JWT login, password change and temporary-password restrictions for all roles, account deactivation/reactivation, stale token rejection, ownership assignment/revocation, HTTP and version-scoped SignalR notifications |

Measurement history regression checks cover the pagination index migration
and rollback, bounded page sizes, exact totals, timestamp ties, traversal
past 100 rows, empty/out-of-range pages, validation, role-specific telemetry
and cross-tenant access, compatibility with the legacy history endpoint,
pager rendering, live refresh selection and access failure handling, and
single-call timestamp batching. With Node.js installed, also run the actual
JavaScript formatting checks (including time zones and DST boundaries):

```powershell
node tests/Nimatic.Frontend.Checks/measurement-time-checks.cjs
```

CSV checks cover full history beyond 100 rows, exact ordering, UTF-8 BOM,
selected time zone, Danish numbers, role-specific columns, header-only
empty history, rejected cross-tenant access, and read-only behaviour. The
frontend tests use a local HTTP server and a synthetic upstream to verify
the native proxy response, single-use/cancelled tickets, cross-site and
oversized requests, chunked forwarding and rejected upstream responses.

The final browser interaction is a separate manual acceptance test. These
checks do not prove the entire system is production-ready.

Tank content checks cover nullable migration and rollback, assignment and
edit validation, scoped role access, customer transfers, inventory reset,
MQTT preservation, frontend request payloads and shared dashboard/detail
rendering. See `docs/tank-content.md` for the acceptance checklist and
deployment compatibility note.

## Optional 100,000-row performance benchmark

With the same isolated test PostgreSQL and MQTT containers running (and
no browser preview running), execute:

```powershell
$env:NIMATIC_TEST_DB_PASSWORD = Read-Host "Local test database password"
dotnet run --project tests/Nimatic.EndToEnd.Checks --no-launch-profile -- --history-benchmark
```

It prints `HISTORY_BENCHMARK` median/min/max loopback HTTP timings and
uncompressed response sizes, `HISTORY_PLAN` for a limited ordered index
probe and `HISTORY_EXPORT` for full streamed CSV and proxy byte parity.
It also cancels a download and checks history is preserved. No production
data, endpoints, or broker are used; the unique test database is dropped.
Timings are informational, not hardware-independent pass/fail thresholds.

## Manual browser acceptance (optional isolated preview)

Start the dedicated loopback test containers first. In a PowerShell terminal
at the repository root, run:

```powershell
$env:NIMATIC_TEST_DB_PASSWORD = Read-Host "Local test database password"
dotnet run --project tests/Nimatic.EndToEnd.Checks --no-launch-profile -- --browser-preview
```

The `BROWSER_PREVIEW` JSON line provides the randomly allocated API URL,
control directory, synthetic login credentials, and two inventory MACs.
The primary `Mac` has 137 synthetic readings; the other unit has one. In a
second terminal at the repository root, use the actual API URL printed above:

```powershell
$env:Backend__BaseUrl = Read-Host "Preview API URL"
$env:DataProtection__KeysPath = Join-Path $env:TEMP ('nimatic-preview-keys-' + [guid]::NewGuid().ToString('N'))
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:55156'
$env:Logging__EventLog__LogLevel__Default = 'None'
dotnet run --project Frontend --no-launch-profile
```

Open `http://127.0.0.1:55156/login` in your own browser. As admin, allocate one
inventory unit to the fixture dealer. As dealer, create a synthetic salesperson,
assign responsibility and verify the other inventory unit is not visible. As
seller, change the temporary password, log in again and assign the unit to a
fixture customer. Verify the owner names on the dashboard for all roles. As
customer, check the device is visible without technical management controls.
To trigger a new measurement, create a file named `publish` inside the printed
control directory. Finally remove the seller's responsibility as dealer and
refresh the seller dashboard; the customer must retain the unit.

Stop the frontend with Ctrl+C and create a file named `stop` in the printed
control directory to end the backend gracefully and drop its unique test DB.
The backend also stops automatically after 25 minutes. Do not run integration
tests or other MQTT applications against the test broker while previewing.
