#! /usr/bin/env pwsh

#Requires -PSEdition Core
#Requires -Version 7

param(
    [Parameter(Mandatory = $false)][switch] $SkipTests,
    [Parameter(Mandatory = $false)][switch] $EnableIntegrationTests
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

if ($null -eq $env:MSBUILDTERMINALLOGGER) {
    $env:MSBUILDTERMINALLOGGER = "auto"
}

$solutionPath = $PSScriptRoot
$sdkFile = Join-Path $solutionPath "global.json"

$libraryProjects = @(
    (Join-Path $solutionPath "src" "JustSaying" "JustSaying.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.Models" "JustSaying.Models.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.Extensions.Aws" "JustSaying.Extensions.Aws.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.Extensions.DependencyInjection.Microsoft" "JustSaying.Extensions.DependencyInjection.Microsoft.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.Extensions.DependencyInjection.StructureMap" "JustSaying.Extensions.DependencyInjection.StructureMap.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.Extensions.OpenTelemetry" "JustSaying.Extensions.OpenTelemetry.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.CloudEvents" "JustSaying.CloudEvents.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.AsyncApi" "JustSaying.AsyncApi.csproj"),
    (Join-Path $solutionPath "src" "JustSaying.AsyncApi.BuildTools" "JustSaying.AsyncApi.BuildTools.csproj")
)

$testProjects = @(
    (Join-Path $solutionPath "tests" "JustSaying.UnitTests" "JustSaying.UnitTests.csproj"),
    (Join-Path $solutionPath "tests" "JustSaying.CloudEvents.Tests" "JustSaying.CloudEvents.Tests.csproj"),
    (Join-Path $solutionPath "tests" "JustSaying.AsyncApi.Tests" "JustSaying.AsyncApi.Tests.csproj"),
    (Join-Path $solutionPath "tests" "JustSaying.Extensions.DependencyInjection.StructureMap.Tests" "JustSaying.Extensions.DependencyInjection.StructureMap.Tests.csproj"),
    (Join-Path $solutionPath "tests" "JustSaying.Extensions.OpenTelemetry.Tests" "JustSaying.Extensions.OpenTelemetry.Tests.csproj"),
    (Join-Path $solutionPath "tests" "JustSaying.Simulation.Tests" "JustSaying.Simulation.Tests.csproj")
)

if ($EnableIntegrationTests -eq $true) {
    $testProjects += (Join-Path $solutionPath "tests" "JustSaying.IntegrationTests" "JustSaying.IntegrationTests.csproj");
}

$dotnetVersion = (Get-Content $sdkFile | Out-String | ConvertFrom-Json).sdk.version

$installDotNetSdk = $false;

if (($null -eq (Get-Command "dotnet" -ErrorAction SilentlyContinue)) -and ($null -eq (Get-Command "dotnet.exe" -ErrorAction SilentlyContinue))) {
    Write-Host "The .NET SDK is not installed."
    $installDotNetSdk = $true
}
else {
    Try {
        $installedDotNetVersion = (dotnet --version 2>&1 | Out-String).Trim()
    }
    Catch {
        $installedDotNetVersion = "?"
    }

    if ($installedDotNetVersion -ne $dotnetVersion) {
        Write-Host "The required version of the .NET SDK is not installed. Expected $dotnetVersion."
        $installDotNetSdk = $true
    }
}

if ($installDotNetSdk -eq $true) {
    $env:DOTNET_INSTALL_DIR = Join-Path "$(Convert-Path "$PSScriptRoot")" ".dotnetcli"
    $sdkPath = Join-Path $env:DOTNET_INSTALL_DIR "sdk\$dotnetVersion"

    if (!(Test-Path $sdkPath)) {
        if (!(Test-Path $env:DOTNET_INSTALL_DIR)) {
            mkdir $env:DOTNET_INSTALL_DIR | Out-Null
        }
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor "Tls12"

        if (($PSVersionTable.PSVersion.Major -ge 6) -And !$IsWindows) {
            $installScript = Join-Path $env:DOTNET_INSTALL_DIR "install.sh"
            Invoke-WebRequest "https://dot.net/v1/dotnet-install.sh" -OutFile $installScript -UseBasicParsing
            chmod +x $installScript
            & $installScript --jsonfile $sdkFile --install-dir "$env:DOTNET_INSTALL_DIR" --no-path
        }
        else {
            $installScript = Join-Path $env:DOTNET_INSTALL_DIR "install.ps1"
            Invoke-WebRequest "https://dot.net/v1/dotnet-install.ps1" -OutFile $installScript -UseBasicParsing
            & $installScript -JsonFile $sdkFile -InstallDir "$env:DOTNET_INSTALL_DIR" -NoPath
        }
    }
}
else {
    $env:DOTNET_INSTALL_DIR = Split-Path -Path (Get-Command dotnet).Path
}

$dotnet = Join-Path $env:DOTNET_INSTALL_DIR "dotnet"

if (($installDotNetSdk -eq $true) -And ($null -eq $env:TF_BUILD)) {
    $env:PATH = "$env:DOTNET_INSTALL_DIR;$env:PATH"
}

function DotNetPack {
    param([string]$Project)

    & $dotnet pack $Project --no-build

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet pack failed with exit code $LASTEXITCODE"
    }
}

function DotNetTest {
    param([string]$Project)

    $additionalArgs = @()

    # Generate test results for codecov
    $testResultsDir = Join-Path $solutionPath "test-results"
    if (!(Test-Path $testResultsDir)) {
        New-Item -ItemType Directory -Path $testResultsDir -Force | Out-Null
    }

    $projectName = [System.IO.Path]::GetFileNameWithoutExtension($Project)
    $projectResultsDir = Join-Path $testResultsDir $projectName
    $additionalArgs += "--report-trx"
    $additionalArgs += "--report-trx-filename"
    $additionalArgs += "${projectName}.trx"
    $additionalArgs += "--results-directory"
    $additionalArgs += $projectResultsDir

    # Enable TUnit's built-in JUnit reporter for Codecov Test Analytics
    $env:TUNIT_ENABLE_JUNIT_REPORTER = "true"
    $env:JUNIT_XML_OUTPUT_PATH = (Join-Path $projectResultsDir "${projectName}-junit.xml")

    $additionalArgs += "--coverage"
    $additionalArgs += "--coverage-output-format"
    $additionalArgs += "cobertura"
    $additionalArgs += "--coverage-output"
    $additionalArgs += "coverage.cobertura.xml"
    $additionalArgs += "--coverage-settings"
    $additionalArgs += (Join-Path $solutionPath "codecoverage.runsettings")

    try {
        & $dotnet test --project $Project --configuration "Release" --no-build $additionalArgs

        if ($LASTEXITCODE -ne 0) {
            throw "dotnet test failed with exit code $LASTEXITCODE"
        }
    }
    finally {
        $env:JUNIT_XML_OUTPUT_PATH = $null
    }
}

Write-Host "Building solution..." -ForegroundColor Green
& $dotnet build --configuration "Release"
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

Write-Host "Creating packages..." -ForegroundColor Green

ForEach ($libraryProject in $libraryProjects) {
    DotNetPack $libraryProject
}

if (-Not $SkipTests) {
    Write-Host "Running tests..." -ForegroundColor Green
    Remove-Item -Path (Join-Path $solutionPath "artifacts" "coverage" "coverage.json") -Force -ErrorAction SilentlyContinue | Out-Null
    ForEach ($testProject in $testProjects) {
        DotNetTest $testProject
    }
}
