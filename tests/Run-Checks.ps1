param(
    [switch]$Integration,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$frontendCsv = Join-Path $repo 'Frontend/Services/MeasurementCsv.cs'
$backendCsv = Join-Path $repo 'NimaticDemo/Services/MeasurementCsv.cs'
if ((Get-FileHash -LiteralPath $frontendCsv).Hash -ne (Get-FileHash -LiteralPath $backendCsv).Hash) {
    throw 'CSV formatter copies differ; keep both Docker project contexts consistent.'
}
Write-Host 'CSV formatter parity verified.'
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
