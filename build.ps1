<#
.SYNOPSIS
    Builds, tests, and publishes WardType as a single-file Windows executable.
.PARAMETER OutputDirectory
    Target directory for the published executable (defaults to 'bin').
.PARAMETER Configuration
    MSBuild configuration ('Release' or 'Debug').
.PARAMETER SkipTests
    Skips running the xUnit & Avalonia Headless test suite before publishing.
#>
param(
    [string]$OutputDirectory = 'bin',
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

function Resolve-DotnetExe {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks 2>$null
        if ($sdks) { return $cmd.Source }
    }
    $localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localDotnet) {
        $sdks = & $localDotnet --list-sdks 2>$null
        if ($sdks) { return $localDotnet }
    }
    throw 'Requires .NET 10.0+ SDK. Install Microsoft.DotNet.SDK.10 to build from source.'
}

$dotnet = Resolve-DotnetExe
$solution = Join-Path $PSScriptRoot 'WardType.sln'
$appProject = Join-Path $PSScriptRoot 'src\WardType.App\WardType.App.csproj'
$output = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $PSScriptRoot $OutputDirectory }

Write-Host "Using .NET SDK: $(& $dotnet --version) ($dotnet)"

if (-not $SkipTests) {
    & $dotnet test $solution -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw 'WardType test suite failed.' }
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
$targetExe = Join-Path $output 'WardType.exe'
$running = Get-Process -Name 'WardType' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $targetExe }
if ($running) {
    Write-Warning "WardType.exe (PID: $($running.Id -join ', ')) is currently running. Please exit WardType from the system tray and re-run build.ps1 to replace $targetExe."
    exit 0
}

& $dotnet publish $appProject -c $Configuration -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=embedded `
    -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw 'WardType publish failed.' }

& $targetExe --export-locales
$localesDir = Join-Path $output 'locales'
$zipPath = Join-Path $output 'WardType-1.0.0-win-x64.zip'
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Compress-Archive -Path $targetExe, $localesDir -DestinationPath $zipPath -Force

Get-Item -LiteralPath $targetExe, $zipPath | Select-Object FullName, Length, LastWriteTime
