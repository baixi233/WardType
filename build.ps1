<#
.SYNOPSIS
    Builds, tests, and publishes WardType as a single-file Windows executable (win-x64 or win-arm64).
.PARAMETER OutputDirectory
    Target directory for the published executable (defaults to 'bin').
.PARAMETER Configuration
    MSBuild configuration ('Release' or 'Debug').
.PARAMETER Runtime
    Target Windows runtime identifier ('win-x64' for AMD64 or 'win-arm64' for ARM64).
.PARAMETER SelfContained
    Bundles the .NET 10 runtime inside the single-file executable (zero runtime prerequisite).
.PARAMETER SkipTests
    Skips running the xUnit & Avalonia Headless test suite before publishing.
.PARAMETER Free
    Builds without WardType Pro.
.PARAMETER ProPublicKey
    Base64 P-256 public key baked into the Pro verifier. Without it (and without the matching
    environment variable) the published build runs as the Free edition.
.PARAMETER ReleaseDateUtc
    Release date (yyyy-MM-dd) baked next to the Pro public key; defaults to today's UTC date.
.PARAMETER UpdateRepository
    GitHub owner/repo the update checker queries (for example baixi233/WardType).
.PARAMETER ProRequestUrl
    Purchase link shown on the Pro screens (for example https://wardtype.com).
#>
param(
    [string]$OutputDirectory = 'bin',
    [string]$Configuration = 'Release',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$Version = '',
    [switch]$SelfContained,
    [switch]$SkipTests,
    [switch]$Free,
    [string]$ProPublicKey = '',
    [string]$ReleaseDateUtc = '',
    [string]$UpdateRepository = '',
    [string]$ProRequestUrl = ''
)

$ErrorActionPreference = 'Stop'

function Resolve-DotnetExe {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks 2>$null
        if ($sdks -match '^10\.0\.\d+ \[') { return $cmd.Source }
    }
    $localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localDotnet) {
        $sdks = & $localDotnet --list-sdks 2>$null
        if ($sdks -match '^10\.0\.\d+ \[') { return $localDotnet }
    }
    throw 'Requires a .NET 10 SDK. Install Microsoft.DotNet.SDK.10 to build from source.'
}

$dotnet = Resolve-DotnetExe
$solution = Join-Path $PSScriptRoot 'WardType.sln'
$appProject = Join-Path $PSScriptRoot 'src\WardType.App\WardType.App.csproj'
$output = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $PSScriptRoot $OutputDirectory }
$proEnabled = -not $Free -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'src\WardType.Pro\WardType.Pro.csproj'))
$editionArgs = @("-p:EnableWardTypePro=$($proEnabled.ToString().ToLowerInvariant())")

Write-Host "Using .NET SDK: $(& $dotnet --version) ($dotnet) | Target: $Runtime (SelfContained=$SelfContained)"

if (-not $SkipTests) {
    & $dotnet test $solution -c $Configuration --nologo @editionArgs
    if ($LASTEXITCODE -ne 0) { throw 'WardType test suite failed.' }
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
$targetExe = Join-Path $output 'WardType.exe'
# AGENTS.md: terminate the running build and its bw.exe children, then overwrite without asking.
$running = Get-Process -Name 'WardType' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $targetExe }
if ($running) {
    Write-Host "Stopping running WardType.exe (PID: $($running.Id -join ', ')) to replace $targetExe."
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    $running | ForEach-Object { try { [void]$_.WaitForExit(5000) } catch { } }
    $running | ForEach-Object { try { $_.Dispose() } catch { } }
}
$appDataPrefix = Join-Path $output 'WardTypeData'
Get-Process -Name 'bw' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($appDataPrefix, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { Write-Host "Stopping $($_.Path) (PID: $($_.Id))."; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }

$propsPath = Join-Path $PSScriptRoot 'Directory.Build.props'
$appVersion = ''
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $appVersion = $Version.Trim().TrimStart('v', 'V')
} elseif (Test-Path -LiteralPath $propsPath) {
    $propsText = Get-Content -LiteralPath $propsPath -Raw
    if ($propsText -match '<Version>([^<]+)</Version>') {
        $appVersion = $Matches[1].Trim()
    }
}
if ([string]::IsNullOrWhiteSpace($appVersion)) {
    throw "Cannot determine the version: set -Version or add <Version> to $propsPath."
}

$selfContainedFlag = if ($SelfContained) { 'true' } else { 'false' }
$resolvedOutput = (Resolve-Path -LiteralPath $output).ProviderPath
$noticesPath = Join-Path $resolvedOutput 'ThirdPartyNotices'
if (Test-Path -LiteralPath $noticesPath) {
    $notices = Get-Item -LiteralPath $noticesPath -Force
    if ($notices.FullName -ne $noticesPath -or !$notices.PSIsContainer -or
        ($notices.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular notices directory at $noticesPath."
    }
    # Remove the notice directory left by earlier builds in a reused output directory.
    Remove-Item -LiteralPath $notices.FullName -Recurse -Force
}
# MSBuild reads these as properties from the environment, so a Pro-capable local build needs them
# exported for the publish call (and for the validation step below).
$previousEnv = @{
    WardTypeProPublicKey = $env:WardTypeProPublicKey
    WardTypeReleaseDateUtc = $env:WardTypeReleaseDateUtc
    WardTypeUpdateRepository = $env:WardTypeUpdateRepository
    WardTypeProRequestUrl = $env:WardTypeProRequestUrl
}
try {
    if (![string]::IsNullOrWhiteSpace($ProPublicKey)) {
        $env:WardTypeProPublicKey = $ProPublicKey.Trim()
    }
    if (![string]::IsNullOrWhiteSpace($ReleaseDateUtc)) {
        $env:WardTypeReleaseDateUtc = $ReleaseDateUtc.Trim()
    } elseif ($proEnabled -and !$Free -and ![string]::IsNullOrWhiteSpace($env:WardTypeProPublicKey) -and
              [string]::IsNullOrWhiteSpace($env:WardTypeReleaseDateUtc)) {
        $env:WardTypeReleaseDateUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
    }
    if (![string]::IsNullOrWhiteSpace($UpdateRepository)) {
        $env:WardTypeUpdateRepository = $UpdateRepository.Trim()
    }
    if (![string]::IsNullOrWhiteSpace($ProRequestUrl)) {
        $env:WardTypeProRequestUrl = $ProRequestUrl.Trim()
    }

    if ($proEnabled -and ![string]::IsNullOrWhiteSpace($env:WardTypeProPublicKey)) {
        Write-Host "Pro build metadata: release date $($env:WardTypeReleaseDateUtc), update repository '$($env:WardTypeUpdateRepository)'."
    } else {
        Write-Host 'Building the Free edition: no Pro public key was provided (pass -ProPublicKey to publish Pro).'
    }

    & $dotnet publish $appProject -c $Configuration -r $Runtime --self-contained $selfContainedFlag `
        -p:Version=$appVersion `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=embedded `
        -o $output --nologo @editionArgs
    if ($LASTEXITCODE -ne 0) { throw "WardType publish ($Runtime) failed." }
}
finally {
    foreach ($name in $previousEnv.Keys) {
        Set-Item -Path "env:$name" -Value $previousEnv[$name]
    }
}


$variant = if ($SelfContained) { "$Runtime-standalone" } else { $Runtime }
$zipPath = Join-Path $output "WardType-$appVersion-$variant.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
$packageFiles = @($targetExe, (Join-Path $PSScriptRoot 'LICENSE'))
if ($proEnabled) {
    $packageFiles += Join-Path $PSScriptRoot 'src\WardType.Pro\LICENSE-COMMERCIAL'
}
Compress-Archive -LiteralPath $packageFiles -DestinationPath $zipPath -Force

Get-Item -LiteralPath $targetExe, $zipPath | Select-Object FullName, Length, LastWriteTime
