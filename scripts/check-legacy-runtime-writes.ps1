<#
.SYNOPSIS
    DEC-06 guard: keep legacy runtime record/relation writes permanently disabled.

.DESCRIPTION
    This check prevents a removed configuration switch from reappearing, verifies that
    backend legacy write routes remain hard-denied, and protects the frontend/E2E adapters
    from silently issuing direct record writes. Intentional negative HTTP tests remain allowed.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $failures = [System.Collections.Generic.List[string]]::new()

    function Count-Matches([string]$Text, [string]$Pattern) {
        return [regex]::Matches($Text, $Pattern).Count
    }

    # Never allow the old configuration switch or fixture override back into executable code.
    # Split the literals so this guard does not match itself.
    $legacySetting = 'Runtime:LegacyRecordWrites' + ':Enabled'
    $legacyArgument = 'legacyRecordWrites' + 'Enabled'
    $extensions = @('.cs', '.csproj', '.json', '.ts', '.tsx', '.js', '.mjs', '.ps1', '.yml', '.yaml')
    $scanRoots = @('src/backend', 'src/frontend/src', 'e2e', 'scripts', 'tests')
    $sourceFiles = @(
        foreach ($relativeRoot in $scanRoots) {
            $root = Join-Path $repoRoot $relativeRoot
            if (Test-Path -LiteralPath $root) {
                Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue |
                    Where-Object {
                        $_.Extension -in $extensions -and
                        $_.FullName -notmatch '[\\/](bin|obj|node_modules|\.git)[\\/]'
                    }
            }
        }
    )
    $switchHits = @(
        Select-String -Path $sourceFiles.FullName -SimpleMatch -Pattern @($legacySetting, $legacyArgument) -ErrorAction SilentlyContinue
    )
    if ($switchHits.Count -gt 0) {
        $examples = ($switchHits | Select-Object -First 5 | ForEach-Object { "$($_.Path):$($_.LineNumber)" }) -join ', '
        $failures.Add("Removed legacy-write configuration was reintroduced: $examples")
    }

    # The server policy is deliberately constant false, independent of IConfiguration/env vars.
    $policyPath = Join-Path $repoRoot 'src/backend/Platform.Api/Endpoints/LegacyWritePolicy.cs'
    if (-not (Test-Path -LiteralPath $policyPath)) {
        $failures.Add('LegacyWritePolicy.cs is missing; preserve a stable 403 compatibility response.')
    }
    else {
        $policyText = Get-Content -LiteralPath $policyPath -Raw
        if ($policyText -notmatch 'IsEnabled\(\)\s*=>\s*false\s*;') {
            $failures.Add('LegacyWritePolicy.IsEnabled must remain hard-coded false; it must not read configuration.')
        }
        if ($policyText -match 'IConfiguration|IOptions|GetValue\s*<|GetSection\s*\(') {
            $failures.Add('LegacyWritePolicy must not depend on runtime configuration.')
        }
    }

    # Each retained legacy write route must still take the permanent 403 path.
    $recordEndpoints = Get-Content -LiteralPath (Join-Path $repoRoot 'src/backend/Platform.Api/Endpoints/RuntimeRecordEndpoints.cs') -Raw
    $relationEndpoints = Get-Content -LiteralPath (Join-Path $repoRoot 'src/backend/Platform.Api/Endpoints/RuntimeRelationEndpoints.cs') -Raw
    if ((Count-Matches $recordEndpoints 'LegacyWritePolicy\.IsEnabled\(\)') -lt 3 -or
        (Count-Matches $recordEndpoints 'LegacyWritePolicy\.Disabled\(context\)') -lt 3) {
        $failures.Add('RuntimeRecordEndpoints POST/PATCH/DELETE must all retain the fixed 403 guard.')
    }
    if ((Count-Matches $relationEndpoints 'LegacyWritePolicy\.IsEnabled\(\)') -lt 2 -or
        (Count-Matches $relationEndpoints 'LegacyWritePolicy\.Disabled\(context\)') -lt 2) {
        $failures.Add('RuntimeRelationEndpoints POST/DELETE must both retain the fixed 403 guard.')
    }

    # No E2E setup script may use a legacy record-write route. The E2E spec is allowed to
    # call it only in the dedicated negative test that asserts LEGACY_WRITE_DISABLED.
    $e2eScriptRoot = Join-Path $repoRoot 'e2e/scripts'
    $e2eScripts = if (Test-Path -LiteralPath $e2eScriptRoot) {
        @(Get-ChildItem -LiteralPath $e2eScriptRoot -Recurse -File -Include '*.js', '*.mjs', '*.ts')
    } else { @() }
    $e2eLegacyCalls = @(
        if ($e2eScripts.Count -gt 0) {
            Select-String -Path $e2eScripts.FullName -Pattern '/entities/.*/records' -ErrorAction SilentlyContinue
        }
    )
    if ($e2eLegacyCalls.Count -gt 0) {
        $examples = ($e2eLegacyCalls | Select-Object -First 5 | ForEach-Object { "$($_.Path):$($_.LineNumber)" }) -join ', '
        $failures.Add("E2E setup still calls a legacy direct-write endpoint: $examples")
    }

    # Frontend compatibility API methods may remain for source compatibility, but they must
    # fail closed before any HTTP write. Reads may continue through GET.
    $adapterPath = Join-Path $repoRoot 'src/frontend/src/ui-runtime/data-adapters/record-api-adapter.ts'
    $adapterTestsPath = Join-Path $repoRoot 'src/frontend/tests/c2-bqm-query-adapter.test.ts'
    if (-not (Test-Path -LiteralPath $adapterPath)) {
        $failures.Add('RecordApiAdapter is missing; review the approved runtime data-access boundary.')
    }
    else {
        $adapterText = Get-Content -LiteralPath $adapterPath -Raw
        if ($adapterText -match 'this\.client\.(post|patch|delete)\s*<') {
            $failures.Add('RecordApiAdapter must never issue HTTP POST/PATCH/DELETE for direct record writes.')
        }
        if ((Count-Matches $adapterText 'throw this\.legacyWriteDisabled\(\);') -lt 3) {
            $failures.Add('RecordApiAdapter create/update/delete must all fail closed.')
        }
    }
    if (-not (Test-Path -LiteralPath $adapterTestsPath) -or
        (Get-Content -LiteralPath $adapterTestsPath -Raw) -notmatch 'fail-closed,? 不发送旧 records POST') {
        $failures.Add('Frontend regression test for the legacy record adapter fail-closed behavior is missing.')
    }

    $e2eSpecPath = Join-Path $repoRoot 'e2e/tests/e2e.spec.ts'
    if (-not (Test-Path -LiteralPath $e2eSpecPath)) {
        $failures.Add('E2E spec is missing the permanent legacy-write denial regression test.')
    }
    else {
        $e2eSpec = Get-Content -LiteralPath $e2eSpecPath -Raw
        if ($e2eSpec -notmatch 'legacy direct record writes stay permanently disabled' -or
            $e2eSpec -notmatch 'LEGACY_WRITE_DISABLED') {
            $failures.Add('E2E must assert that a legacy direct record write returns LEGACY_WRITE_DISABLED.')
        }
    }

    if ($failures.Count -gt 0) {
        Write-Host 'LEGACY RUNTIME WRITE GUARD: FAILED' -ForegroundColor Red
        foreach ($failure in $failures) {
            Write-Host "  - $failure"
        }
        exit 1
    }

    Write-Host 'LEGACY RUNTIME WRITE GUARD: OK (configuration switch absent; backend, frontend and E2E remain fail-closed)' -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
