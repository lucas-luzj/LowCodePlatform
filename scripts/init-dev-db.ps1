<#
.SYNOPSIS
    Initialize the local development database (default lowcode_dev): create the database,
    apply migrations 001-005 in order, and optionally seed base authorization data.

.DESCRIPTION
    The connection string is taken from -ConnectionString or the PG_CONNECTION_STRING environment
    variable (never store real passwords in the repository). API keys are hashed with SHA-256
    (lowercase hex) in-process and only the hash is written to auth.principal.api_key_hash.
    Requires psql (auto-detected from PATH or the PostgreSQL install directory, or pass -PsqlPath).

.PARAMETER ConnectionString
    PostgreSQL connection string, e.g.
    "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME".

.PARAMETER Database
    Target development database name, default lowcode_dev.

.PARAMETER PsqlPath
    Optional explicit path to psql.exe.

.PARAMETER SeedDemoAuth
    Seed base authorization data (departments dept_sales/dept_other, roles sales_rep/sales_manager,
    principals sales.rep.a / sales.rep.b / sales.manager). Entity access policies
    (auth.access_policy) must still be configured per application after importing definitions.

.PARAMETER SalesRepAKey
    Raw API key for sales.rep.a. When omitted with -SeedDemoAuth a random key is generated and printed once.

.PARAMETER SalesRepBKey
    Raw API key for sales.rep.b. Same behavior as -SalesRepAKey.

.PARAMETER ManagerKey
    Raw API key for sales.manager. Same behavior as -SalesRepAKey.

.EXAMPLE
    $env:PG_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
    ./scripts/init-dev-db.ps1 -SeedDemoAuth
#>
[CmdletBinding()]
param(
    [string]$ConnectionString = $env:PG_CONNECTION_STRING,
    [string]$Database = 'lowcode_dev',
    [string]$PsqlPath,
    [switch]$SeedDemoAuth,
    [string]$SalesRepAKey,
    [string]$SalesRepBKey,
    [string]$ManagerKey
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    throw 'Connection string is required. Pass -ConnectionString or set the PG_CONNECTION_STRING environment variable.'
}

if ($Database -notmatch '^[a-z][a-z0-9_]{0,62}$') {
    throw "Database name '$Database' must match ^[a-z][a-z0-9_]{0,62}$."
}

function ConvertFrom-ConnectionString {
    param([string]$Value)

    $parts = @{}
    foreach ($segment in $Value.Split(';')) {
        $trimmed = $segment.Trim()
        if ($trimmed.Length -eq 0) { continue }
        $index = $trimmed.IndexOf('=')
        if ($index -le 0) { continue }
        $parts[$trimmed.Substring(0, $index).Trim().ToLowerInvariant()] = $trimmed.Substring($index + 1).Trim()
    }

    $hostValue = $parts['host']
    if ([string]::IsNullOrWhiteSpace($hostValue)) { $hostValue = $parts['server'] }
    if ([string]::IsNullOrWhiteSpace($hostValue)) { throw 'Connection string must declare Host (or Server).' }

    $portValue = $parts['port']
    if ([string]::IsNullOrWhiteSpace($portValue)) { $portValue = '5432' }

    $userValue = $parts['username']
    if ([string]::IsNullOrWhiteSpace($userValue)) { $userValue = $parts['user id'] }
    if ([string]::IsNullOrWhiteSpace($userValue)) { $userValue = $parts['user'] }
    if ([string]::IsNullOrWhiteSpace($userValue)) { throw 'Connection string must declare Username.' }

    $passwordValue = $parts['password']
    $adminDatabase = $parts['database']
    if ([string]::IsNullOrWhiteSpace($adminDatabase)) { $adminDatabase = 'postgres' }

    [pscustomobject]@{
        Host          = $hostValue
        Port          = $portValue
        Username      = $userValue
        Password      = $passwordValue
        AdminDatabase = $adminDatabase
    }
}

function Resolve-PsqlPath {
    param([string]$Explicit)

    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path -LiteralPath $Explicit)) { throw "psql not found at '$Explicit'." }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }

    $fromPath = Get-Command psql -ErrorAction SilentlyContinue
    if ($null -ne $fromPath) { return $fromPath.Source }

    $candidates = Get-ChildItem -Path (Join-Path $env:ProgramFiles 'PostgreSQL') -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'bin\psql.exe' } |
        Where-Object { Test-Path -LiteralPath $_ }

    $first = $candidates | Select-Object -First 1
    if ($null -eq $first) {
        throw 'psql.exe was not found. Install PostgreSQL client tools or pass -PsqlPath.'
    }

    return $first
}

function ConvertTo-Sha256Hex {
    param([string]$RawValue)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($RawValue))
    }
    finally {
        $sha.Dispose()
    }

    return (-join ($bytes | ForEach-Object { $_.ToString('x2') }))
}

function New-RandomApiKey {
    $buffer = New-Object byte[] 24
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $rng.GetBytes($buffer)
    }
    finally {
        $rng.Dispose()
    }

    return 'dev_' + (-join ($buffer | ForEach-Object { $_.ToString('x2') }))
}

function Invoke-Psql {
    param([string[]]$Arguments)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $psql @Arguments 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($exitCode -ne 0) {
        throw "psql failed (exit code $exitCode): $($output | Out-String)"
    }

    return ($output | Out-String)
}

$target = ConvertFrom-ConnectionString -Value $ConnectionString
$psql = Resolve-PsqlPath -Explicit $PsqlPath
$repoRoot = Split-Path -Parent $PSScriptRoot
$migrationsDir = Join-Path $repoRoot 'database\migrations'
$migrationFiles = @(
    '001_definition_schema.sql',
    '002_business_record.sql',
    '003_record_relation_and_mapping.sql',
    '004_authorization_schema.sql',
    '005_principal_department.sql'
)

foreach ($file in $migrationFiles) {
    $full = Join-Path $migrationsDir $file
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Migration file not found: $full"
    }
}

$previousPgPassword = $env:PGPASSWORD
$env:PGPASSWORD = $target.Password
try {
    $baseArgs = @(
        '-h', $target.Host,
        '-p', $target.Port,
        '-U', $target.Username,
        '-X',
        '-q',
        '--no-psqlrc',
        '-v', 'ON_ERROR_STOP=1'
    )

    $exists = Invoke-Psql -Arguments ($baseArgs + @('-d', $target.AdminDatabase, '-tAc', "SELECT 1 FROM pg_database WHERE datname = '$Database'"))
    if ([string]::IsNullOrWhiteSpace($exists.Trim())) {
        Write-Host "Creating database '$Database'..."
        Invoke-Psql -Arguments ($baseArgs + @('-d', $target.AdminDatabase, '-c', "CREATE DATABASE `"$Database`"")) | Out-Null
    }
    else {
        Write-Host "Database '$Database' already exists; continuing with idempotent migrations."
    }

    foreach ($file in $migrationFiles) {
        Write-Host "Applying $file ..."
        Invoke-Psql -Arguments ($baseArgs + @('-d', $Database, '-f', (Join-Path $migrationsDir $file))) | Out-Null
    }

    if ($SeedDemoAuth) {
        if ([string]::IsNullOrWhiteSpace($SalesRepAKey)) { $SalesRepAKey = New-RandomApiKey }
        if ([string]::IsNullOrWhiteSpace($SalesRepBKey)) { $SalesRepBKey = New-RandomApiKey }
        if ([string]::IsNullOrWhiteSpace($ManagerKey)) { $ManagerKey = New-RandomApiKey }

        $hashA = ConvertTo-Sha256Hex -RawValue $SalesRepAKey
        $hashB = ConvertTo-Sha256Hex -RawValue $SalesRepBKey
        $hashM = ConvertTo-Sha256Hex -RawValue $ManagerKey

        $seedSql = @'
BEGIN;

INSERT INTO auth.department (id, code, name)
VALUES ('10000000-0000-0000-0000-000000000001', 'dept_sales', 'Sales Department')
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.department (id, code, name)
VALUES ('10000000-0000-0000-0000-000000000002', 'dept_other', 'Other Department')
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.role (id, code, name)
VALUES ('20000000-0000-0000-0000-000000000001', 'sales_rep', 'Sales Representative')
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.role (id, code, name)
VALUES ('20000000-0000-0000-0000-000000000002', 'sales_manager', 'Sales Manager')
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.principal (id, username, display_name, department_id, api_key_hash, is_active)
VALUES
    ('30000000-0000-0000-0000-000000000001', 'sales.rep.a', 'Sales Rep A',
     (SELECT id FROM auth.department WHERE code = 'dept_sales'), :'rep_a_hash', TRUE),
    ('30000000-0000-0000-0000-000000000002', 'sales.rep.b', 'Sales Rep B',
     (SELECT id FROM auth.department WHERE code = 'dept_sales'), :'rep_b_hash', TRUE),
    ('30000000-0000-0000-0000-000000000003', 'sales.manager', 'Sales Manager',
     (SELECT id FROM auth.department WHERE code = 'dept_sales'), :'manager_hash', TRUE)
ON CONFLICT (username) DO UPDATE
SET display_name = EXCLUDED.display_name,
    department_id = EXCLUDED.department_id,
    api_key_hash = EXCLUDED.api_key_hash,
    is_active = TRUE;

INSERT INTO auth.principal_department (principal_id, department_id, is_primary, is_manager, is_active)
VALUES
    ('30000000-0000-0000-0000-000000000001', (SELECT id FROM auth.department WHERE code = 'dept_sales'), TRUE, FALSE, TRUE),
    ('30000000-0000-0000-0000-000000000002', (SELECT id FROM auth.department WHERE code = 'dept_sales'), TRUE, FALSE, TRUE),
    ('30000000-0000-0000-0000-000000000003', (SELECT id FROM auth.department WHERE code = 'dept_sales'), TRUE, TRUE, TRUE)
ON CONFLICT (principal_id, department_id) DO UPDATE
SET is_primary = EXCLUDED.is_primary,
    is_manager = EXCLUDED.is_manager,
    is_active = TRUE;

INSERT INTO auth.principal_role (principal_id, role_id, scope_department_id)
VALUES
    ('30000000-0000-0000-0000-000000000001', (SELECT id FROM auth.role WHERE code = 'sales_rep'),
     (SELECT id FROM auth.department WHERE code = 'dept_sales')),
    ('30000000-0000-0000-0000-000000000002', (SELECT id FROM auth.role WHERE code = 'sales_rep'),
     (SELECT id FROM auth.department WHERE code = 'dept_sales')),
    ('30000000-0000-0000-0000-000000000003', (SELECT id FROM auth.role WHERE code = 'sales_manager'),
     (SELECT id FROM auth.department WHERE code = 'dept_sales'))
ON CONFLICT DO NOTHING;

COMMIT;
'@

        $seedFile = Join-Path ([System.IO.Path]::GetTempPath()) ("lowcode-seed-" + [Guid]::NewGuid().ToString('N') + ".sql")
        try {
            [System.IO.File]::WriteAllText($seedFile, $seedSql, (New-Object System.Text.UTF8Encoding($false)))
            Invoke-Psql -Arguments ($baseArgs + @(
                '-d', $Database,
                '-v', "rep_a_hash=$hashA",
                '-v', "rep_b_hash=$hashB",
                '-v', "manager_hash=$hashM",
                '-f', $seedFile)) | Out-Null
        }
        finally {
            Remove-Item -LiteralPath $seedFile -Force -ErrorAction SilentlyContinue
        }

        Write-Host ''
        Write-Host 'Demo auth principals seeded (store these keys securely; only SHA-256 hashes are persisted):'
        Write-Host "  sales.rep.a   : $SalesRepAKey"
        Write-Host "  sales.rep.b   : $SalesRepBKey"
        Write-Host "  sales.manager : $ManagerKey"
        Write-Host ''
        Write-Host 'Note: auth.access_policy rows must be configured per application/entity after importing a definition package.'
    }

    Write-Host "Database '$Database' initialized (migrations 001-005 applied)."
}
finally {
    if ($null -eq $previousPgPassword) {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    }
    else {
        $env:PGPASSWORD = $previousPgPassword
    }
}
