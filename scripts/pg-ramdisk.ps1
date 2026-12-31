<#
.SYNOPSIS
    Manage a throwaway PostgreSQL 18 test instance on a RAM disk (e.g. ImDisk R:).

.DESCRIPTION
    Alternative (not the project default). The project test database is pgserve on the RAM disk:
    see scripts/pgserve-testdb.ps1 (pgserve --data R:\pgserve-data). This initdb-based script is
    kept only as a fallback when pgserve is unavailable.

    Creates an isolated PostgreSQL cluster (default R:\pgtest\data, port 5433) used only by
    integration tests. It never touches the system PostgreSQL service on 5432.
    The cluster is initialized with the same encoding/locale as the system cluster so test
    behavior is identical, and with test-only tuning (fsync=off, synchronous_commit=off,
    full_page_writes=off, autovacuum=off) because a RAM disk is volatile anyway.

    Usage:
      powershell -File scripts\pg-ramdisk.ps1 init     # first time (or after RAM disk reset)
      powershell -File scripts\pg-ramdisk.ps1 start
      powershell -File scripts\pg-ramdisk.ps1 status
      powershell -File scripts\pg-ramdisk.ps1 stop

    Then run tests against it:
      $env:PG_TEST_CONNECTION_STRING = 'Host=localhost;Port=5433;Database=postgres;Username=postgres;Password=postgres'
      dotnet test tests/Operation.IntegrationTests --no-build

.PARAMETER Action
    init | start | stop | restart | status

.PARAMETER DataDir
    Cluster data directory. Default R:\pgtest\data.

.PARAMETER Port
    TCP port for the test instance. Default 5433 (system instance stays on 5432).

.PARAMETER PgBin
    PostgreSQL 18 bin directory.
#>
[CmdletBinding()]
param(
    [ValidateSet('init', 'start', 'stop', 'restart', 'status')]
    [string]$Action = 'status',
    [string]$DataDir = 'R:\pgtest\data',
    [int]$Port = 5433,
    [string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin',
    [string]$Locale = 'Chinese (Simplified)_China.936'
)

$ErrorActionPreference = 'Stop'
$pgCtl = Join-Path $PgBin 'pg_ctl.exe'
$initDb = Join-Path $PgBin 'initdb.exe'
$psql = Join-Path $PgBin 'psql.exe'
$pgIsReady = Join-Path $PgBin 'pg_isready.exe'
$logFile = Join-Path (Split-Path -Parent $DataDir) 'pg.log'

function Test-Ready {
    & $pgIsReady -h localhost -p $Port -q 2>$null | Out-Null
    return ($LASTEXITCODE -eq 0)
}

function Invoke-Init {
    if (Test-Path (Join-Path $DataDir 'PG_VERSION')) {
        Write-Host "Already initialized: $DataDir" -ForegroundColor Yellow
        return
    }
    $parent = Split-Path -Parent $DataDir
    if (-not (Test-Path $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    & $initDb -D $DataDir -U postgres --auth=trust -E UTF8 --locale=$Locale
    if ($LASTEXITCODE -ne 0) { throw "initdb failed with exit code $LASTEXITCODE" }

    Add-Content -Path (Join-Path $DataDir 'postgresql.conf') -Value @"

# --- test-only settings (RAM disk) ---
port = $Port
listen_addresses = 'localhost'
fsync = off
synchronous_commit = off
full_page_writes = off
wal_level = replica
max_wal_size = 1024MB
shared_buffers = 256MB
autovacuum = off
"@
    Write-Host "Initialized $DataDir on port $Port (locale: $Locale)" -ForegroundColor Green
}

function Invoke-Start {
    if (-not (Test-Path (Join-Path $DataDir 'PG_VERSION'))) {
        throw "Data directory not initialized: $DataDir. Run '$PSCommandPath init' first."
    }
    if (Test-Ready) {
        Write-Host "Already running on port $Port" -ForegroundColor Yellow
        return
    }
    Start-Process -FilePath $pgCtl -ArgumentList @('-D', $DataDir, '-l', $logFile, 'start') -WindowStyle Hidden
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-Ready) {
            Write-Host "Started PostgreSQL on localhost:$Port (data: $DataDir)" -ForegroundColor Green
            Write-Host "PG_TEST_CONNECTION_STRING=Host=localhost;Port=$Port;Database=postgres;Username=postgres;Password=postgres"
            return
        }
    }
    throw "PostgreSQL did not become ready. Check log: $logFile"
}

function Invoke-Stop {
    if (-not (Test-Ready)) {
        Write-Host "Not running on port $Port" -ForegroundColor Yellow
        return
    }
    & $pgCtl -D $DataDir stop -m fast | Out-Null
    Write-Host "Stopped PostgreSQL on port $Port" -ForegroundColor Green
}

switch ($Action) {
    'init'    { Invoke-Init; Invoke-Start }
    'start'   { Invoke-Start }
    'stop'    { Invoke-Stop }
    'restart' { Invoke-Stop; Invoke-Start }
    'status'  {
        if (Test-Ready) {
            Write-Host "Running on localhost:$Port (data: $DataDir)" -ForegroundColor Green
            $env:PGPASSWORD = 'postgres'
            & $psql -h localhost -p $Port -U postgres -d postgres -tAc "SELECT version(); SHOW data_directory; SHOW fsync;"
        }
        else {
            Write-Host "Not running on port $Port" -ForegroundColor Yellow
            exit 1
        }
    }
}
