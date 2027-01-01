<#
.SYNOPSIS
    Clean-baseline guard (DEC-08): ensure build artifacts and stale BusinessModule binaries are
    never tracked, no source-less BusinessModule project references exist, and .gitignore keeps
    bin/ and obj/ ignored.

.DESCRIPTION
    Run from any directory; the script resolves the repository root from its own location.
    Exit code 0 = baseline clean; 1 = at least one violation printed.

    Checks:
      1. No tracked files under bin/ or obj/, and no tracked *.dll / *.pdb / *.deps.json.
      2. No tracked file whose path mentions BusinessModule (stale Phase D build artifacts).
      3. No *.sln / *.csproj reference to BusinessModule without a matching source project.
      4. No BusinessModule* files left in local bin/ or obj/ folders (stale build residue).
      5. .gitignore ignores bin/ and obj/.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $failures = [System.Collections.Generic.List[string]]::new()

    # 1) tracked build artifacts
    $trackedArtifacts = @(git ls-files | Where-Object {
            $_ -match '(^|/)(bin|obj)/' -or $_ -match '\.(dll|pdb|deps\.json)$'
        })
    if ($trackedArtifacts.Count -gt 0) {
        $failures.Add("Tracked build artifacts ($($trackedArtifacts.Count)): $($trackedArtifacts[0..([Math]::Min(4, $trackedArtifacts.Count - 1))] -join ', ')")
    }

    # 2) tracked BusinessModule artifacts (stale Phase D binaries)
    $trackedBusinessModule = @(git ls-files | Where-Object {
            $_ -match '(^|/)(bin|obj)/' -and $_ -match 'BusinessModule'
        })
    if ($trackedBusinessModule.Count -gt 0) {
        $failures.Add("Tracked BusinessModule artifacts ($($trackedBusinessModule.Count)): $($trackedBusinessModule[0..([Math]::Min(4, $trackedBusinessModule.Count - 1))] -join ', ')")
    }

    # 3) project references to BusinessModule without source project
    $sourceProjects = @(Get-ChildItem -Path (Join-Path $repoRoot 'src') -Recurse -Filter '*BusinessModule*.csproj' -ErrorAction SilentlyContinue)
    $projectRefs = @(Get-ChildItem -Path $repoRoot -Recurse -Include '*.sln', '*.csproj' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
        Select-String -Pattern 'BusinessModule' -List)
    if ($projectRefs.Count -gt 0 -and $sourceProjects.Count -eq 0) {
        $failures.Add("BusinessModule project references without source project: $((($projectRefs | ForEach-Object { $_.Path }) | Select-Object -First 3) -join ', ')")
    }

    # 4) stale BusinessModule files under local bin/obj
    $staleLocal = @(Get-ChildItem -Path $repoRoot -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '[\\/](bin|obj)[\\/]' -and $_.Name -match '^BusinessModule' })
    if ($staleLocal.Count -gt 0) {
        $failures.Add("Stale local BusinessModule build residue ($($staleLocal.Count) files, first: $($staleLocal[0].FullName))")
    }

    # 5) .gitignore keeps bin/ and obj/ ignored
    $gitignore = Join-Path $repoRoot '.gitignore'
    $ignoreText = if (Test-Path $gitignore) { Get-Content $gitignore -Raw } else { '' }
    foreach ($pattern in 'bin/', 'obj/') {
        if ($ignoreText -notmatch "(?m)^\s*$([regex]::Escape($pattern))\s*$") {
            $failures.Add(".gitignore is missing '$pattern'")
        }
    }

    if ($failures.Count -gt 0) {
        Write-Host 'CLEAN-BASELINE CHECK: FAILED' -ForegroundColor Red
        foreach ($failure in $failures) {
            Write-Host "  - $failure"
        }
        exit 1
    }

    Write-Host 'CLEAN-BASELINE CHECK: OK (no tracked build artifacts, no stale BusinessModule residue, .gitignore guards bin/obj)' -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
