#! /usr/bin/env pwsh

<#
.SYNOPSIS
    Checks that the dependencies declared by the built NuGet packages match the checked-in baseline.

.DESCRIPTION
    Each published package declares minimum versions (floors) for its dependencies. Those floors are
    kept low on purpose (see eng/LibraryDependencies.props), so any change to them must be deliberate
    and reviewed. This script reads the .nuspec of each .nupkg, lists every external dependency per
    target framework, and compares the list with eng/package-dependencies.txt. Dependencies between
    the packages built here are ignored, because their versions change with every build.

    The check fails on any difference, including new, removed, raised or lowered dependencies.

.PARAMETER PackagesPath
    The directory containing the .nupkg files to check.

.PARAMETER BaselinePath
    The baseline file to compare against.

.PARAMETER Update
    Rewrite the baseline from the packages instead of checking them.

.EXAMPLE
    ./build.ps1 -SkipTests
    ./eng/Test-PackageDependencies.ps1 -Update
#>

#Requires -PSEdition Core
#Requires -Version 7

param(
    [Parameter(Mandatory = $false)][string] $PackagesPath = (Join-Path $PSScriptRoot ".." "artifacts" "package" "release"),
    [Parameter(Mandatory = $false)][string] $BaselinePath = (Join-Path $PSScriptRoot "package-dependencies.txt"),
    [Parameter(Mandatory = $false)][switch] $Update
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-Nuspec {
    param([string]$PackagePath)

    $archive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $entry = $archive.Entries | Where-Object { $_.FullName -notmatch "/" -and $_.Name.EndsWith(".nuspec") } | Select-Object -First 1
        if ($null -eq $entry) {
            throw "No .nuspec file found in $PackagePath."
        }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try {
            return [xml]$reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }
}

# Use only the newest build of each package, so stale packages in a local artifacts folder are ignored.
$nuspecs = Get-ChildItem -Path $PackagesPath -Filter "*.nupkg" |
    ForEach-Object { [pscustomobject]@{ File = $_; Nuspec = Get-Nuspec $_.FullName } } |
    Group-Object { $_.Nuspec.package.metadata.id } |
    ForEach-Object { ($_.Group | Sort-Object { $_.File.LastWriteTimeUtc } -Descending | Select-Object -First 1).Nuspec }

if ($nuspecs.Count -eq 0) {
    throw "No .nupkg files found in $PackagesPath."
}

$builtPackages = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($nuspec in $nuspecs) {
    $builtPackages.Add($nuspec.package.metadata.id) | Out-Null
}

$lines = [System.Collections.Generic.List[string]]::new()
foreach ($nuspec in $nuspecs) {
    $packageId = $nuspec.package.metadata.id
    $dependencies = $nuspec.package.metadata.dependencies
    if ($null -eq $dependencies) {
        continue
    }
    foreach ($group in @($dependencies.group)) {
        if ($null -eq $group) {
            continue
        }
        foreach ($dependency in @($group.dependency)) {
            if ($null -eq $dependency -or $builtPackages.Contains($dependency.id)) {
                continue
            }
            $lines.Add("$packageId ($($group.targetFramework)): $($dependency.id) $($dependency.version)")
        }
    }
}

$actual = [string[]]($lines | Select-Object -Unique)
[Array]::Sort($actual, [StringComparer]::Ordinal)

if ($Update) {
    $header = @(
        "# Dependencies declared by the published NuGet packages, one per package and target framework."
        "# Checked by eng/Test-PackageDependencies.ps1 in CI. Regenerate after a deliberate change with:"
        "#   ./build.ps1 -SkipTests; ./eng/Test-PackageDependencies.ps1 -Update"
    )
    [System.IO.File]::WriteAllText($BaselinePath, ((@($header) + $actual) -join "`n") + "`n")
    Write-Host "Updated $BaselinePath with $($actual.Count) dependencies."
    exit 0
}

$expected = [string[]](Get-Content -Path $BaselinePath | Where-Object { $_ -and -not $_.StartsWith("#") })

$added = [string[]]($actual | Where-Object { $expected -cnotcontains $_ })
$removed = [string[]]($expected | Where-Object { $actual -cnotcontains $_ })

if ($added.Count -eq 0 -and $removed.Count -eq 0) {
    Write-Host "Package dependencies match $BaselinePath ($($actual.Count) dependencies)." -ForegroundColor Green
    exit 0
}

Write-Host "Package dependencies differ from $BaselinePath." -ForegroundColor Red
foreach ($line in $removed) {
    Write-Host "  - $line" -ForegroundColor Red
}
foreach ($line in $added) {
    Write-Host "  + $line" -ForegroundColor Yellow
}
Write-Host ""
Write-Host "Published dependency versions are minimums that consumers must satisfy, so keep them as low as possible."
Write-Host "If this change is deliberate, update eng/package-dependencies.txt with: ./eng/Test-PackageDependencies.ps1 -Update"

if ($env:GITHUB_ACTIONS -eq "true") {
    Write-Output "::error file=eng/package-dependencies.txt::The dependencies declared by the NuGet packages differ from eng/package-dependencies.txt. See the job log for details."
}

exit 1
