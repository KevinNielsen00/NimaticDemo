param(
    [switch]$Integration,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$checks = @('Parser', 'Telemetry', 'Frontend')
if ($Integration) {
    if ([string]::IsNullOrWhiteSpace($env:NIMATIC_TEST_DB_PASSWORD)) {
        throw 'Set NIMATIC_TEST_DB_PASSWORD for the dedicated local PostgreSQL test server.'
    }
    $checks += @('Database', 'Ownership', 'Api', 'EndToEnd')
}

foreach ($check in $checks) {
    $name = "Nimatic.$check.Checks"
    $project = Join-Path $PSScriptRoot "$name/$name.csproj"
    Write-Host "`n=== $name ==="
    $arguments = @('run', '--project', $project, '--no-launch-profile')
    if ($NoRestore) {
        $arguments += '--no-restore'
    }
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$name failed (exit code $LASTEXITCODE)."
    }
}

Write-Host "`nAll $($checks.Count) selected suites passed."
