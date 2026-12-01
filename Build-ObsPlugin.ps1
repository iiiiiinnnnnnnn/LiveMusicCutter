param(
    [string]$ObsSdk = "",
    [string]$ObsPath = (Join-Path $env:ProgramFiles "obs-studio"),
    [switch]$NoInstall,
    [switch]$InstallOnly
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Run-Command([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Program failed: $LASTEXITCODE"
    }
}

$packagePath = Join-Path $PSScriptRoot "artifacts\obs-package"

function Assert-ObsClosed {
    if (Get-Process -Name obs64 -ErrorAction SilentlyContinue) {
        throw "Close OBS Studio before installing the plugin, then run this script again."
    }
}

function Install-ObsPackage([string]$Destination) {
    Assert-ObsClosed

    $sourceDll = Join-Path $packagePath "obs-plugins\64bit\live-music-cutter.dll"
    $sourceManaged = Join-Path $packagePath "data\obs-plugins\live-music-cutter\managed"
    if (!(Test-Path -LiteralPath $sourceDll -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $sourceManaged "LiveMusicCutter.Plugin.dll") -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $sourceManaged "nethost.dll") -PathType Leaf)) {
        throw "Plugin package is incomplete. Build the plugin first."
    }

    # Elevate only the installation step, not the build or dependency downloads.
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host "Requesting administrator permission to install the plugin..."
        $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -InstallOnly -ObsPath "{1}"' -f $PSCommandPath, $Destination
        $process = Start-Process -FilePath (Join-Path $PSHOME "powershell.exe") -ArgumentList $arguments -Verb RunAs -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            throw "Plugin installation failed (exit code $($process.ExitCode))."
        }
        return
    }

    $destinationBin = Join-Path $Destination "obs-plugins\64bit"
    $destinationManaged = Join-Path $Destination "data\obs-plugins\live-music-cutter\managed"
    New-Item -ItemType Directory -Force -Path $destinationBin, $destinationManaged | Out-Null

    # Update only LiveMusicCutter files; leave other OBS plugins and settings untouched.
    Copy-Item -Path (Join-Path $sourceManaged "*") -Destination $destinationManaged -Recurse -Force
    Copy-Item -LiteralPath $sourceDll -Destination $destinationBin -Force
}

if ($InstallOnly -and $NoInstall) {
    throw "-InstallOnly and -NoInstall cannot be used together."
}

if (!$NoInstall) {
    $ObsPath = (Resolve-Path -LiteralPath $ObsPath).ProviderPath.TrimEnd('\')
    if (!(Test-Path -LiteralPath (Join-Path $ObsPath "bin\64bit\obs64.exe") -PathType Leaf)) {
        throw "OBS Studio was not found at $ObsPath. Specify -ObsPath with the OBS installation folder."
    }
    Assert-ObsClosed
}

if ($InstallOnly) {
    Install-ObsPackage $ObsPath
    Write-Host "Installed: $ObsPath"
    exit 0
}

# Select a Windows CMake that supports the Visual Studio 2022 generator.
function Find-VisualStudioCMake {
    $candidates = @()
    $relativePath = "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"

    if ($env:VSINSTALLDIR) {
        $candidates += (Join-Path $env:VSINSTALLDIR $relativePath)
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installations = & $vswhere -products '*' -version '[17.0,18.0)' -property installationPath
        foreach ($installation in $installations) {
            $candidates += (Join-Path $installation $relativePath)
        }
    }

    $candidates += (Join-Path $env:ProgramFiles "CMake\bin\cmake.exe")
    $commands = Get-Command cmake.exe -All -ErrorAction SilentlyContinue
    foreach ($command in $commands) {
        $candidates += $command.Source
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (!(Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        $helpText = & $candidate --help 2>$null | Out-String
        if ($LASTEXITCODE -eq 0 -and $helpText -match '(?m)^\s*\*?\s*Visual Studio 17 2022\s*=') {
            return $candidate
        }
    }

    throw "No CMake with Visual Studio 17 2022 generator found. Install Desktop development with C++ and C++ CMake tools for Windows in Visual Studio Installer."
}

$cmake = Find-VisualStudioCMake
Write-Host "CMake: $cmake"

$root = $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$managed = Join-Path $artifacts "managed"
$package = Join-Path $artifacts "obs-package"
$nativeSource = Join-Path $root "LiveMusicCutter.Plugin\Native"
$dotnetRoot = Split-Path (Get-Command dotnet.exe).Source
$hostPack = Join-Path $dotnetRoot "packs\Microsoft.NETCore.App.Host.win-x64"
$hostVersion = Get-ChildItem $hostPack -Directory | Where-Object { $_.Name -match '^9\.0\.\d+$' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$hostVersion) { throw "Install the .NET 9 x64 SDK." }
$nativeDir = Join-Path $hostVersion.FullName "runtimes\win-x64\native"
if (!(Test-Path (Join-Path $nativeDir "nethost.dll"))) { throw "Missing .NET native host DLL (nethost.dll)." }

Run-Command dotnet @("publish", "LiveMusicCutter.Plugin", "-c", "Release", "-r", "win-x64", "--self-contained", "false", "-o", $managed)

if ($ObsSdk) {
    # Use a locally prepared libobs SDK if one is already available.
    $build = Join-Path $artifacts "native-sdk"
    Run-Command $cmake @("-S", $nativeSource, "-B", $build, "-G", "Visual Studio 17 2022", "-A", "x64", "-DCMAKE_PREFIX_PATH=$ObsSdk", "-DDOTNET_NATIVE_DIR=$nativeDir")
    Run-Command $cmake @("--build", $build, "--config", "Release", "--target", "live-music-cutter")
    $dll = Join-Path $build "Release\live-music-cutter.dll"
} else {
    # The official template downloads and builds the libobs development dependencies.
    $template = Join-Path $artifacts "obs-plugintemplate"
    if (!(Test-Path (Join-Path $template "buildspec.json"))) {
        New-Item -ItemType Directory -Force $artifacts | Out-Null
        Run-Command git @("clone", "--depth", "1", "https://github.com/obsproject/obs-plugintemplate.git", $template)
    }
    $specPath = Join-Path $template "buildspec.json"
    $spec = Get-Content $specPath -Raw | ConvertFrom-Json
    $spec.name = "live-music-cutter"
    $spec.displayName = "Live Music Cutter"
    $spec.version = "0.6.1"
    $spec | ConvertTo-Json -Depth 20 | Set-Content $specPath -Encoding ASCII
    Write-Host "OBS SDK version: $($spec.dependencies.'obs-studio'.version)"
    Copy-Item (Join-Path $nativeSource "obs_filter.cpp") (Join-Path $template "src\obs_filter.cpp") -Force
    Copy-Item (Join-Path $nativeSource "Template.CMakeLists.txt") (Join-Path $template "CMakeLists.txt") -Force
    $build = Join-Path $template "build-lmc"
    Run-Command $cmake @("-S", $template, "-B", $build, "-G", "Visual Studio 17 2022", "-A", "x64", "-DDOTNET_NATIVE_DIR=$nativeDir")
    Run-Command $cmake @("--build", $build, "--config", "Release", "--target", "live-music-cutter")
    $dll = Join-Path $build "Release\live-music-cutter.dll"
}
if (!(Test-Path $dll)) { throw "Plugin DLL was not found: $dll" }

$bin = Join-Path $package "obs-plugins\64bit"
$data = Join-Path $package "data\obs-plugins\live-music-cutter\managed"
New-Item -ItemType Directory -Force $bin, $data | Out-Null
Copy-Item $dll $bin -Force
Copy-Item (Join-Path $managed "*") $data -Recurse -Force
Copy-Item (Join-Path $nativeDir "nethost.dll") $data -Force
Write-Host "Package: $package"
if ($NoInstall) {
    Write-Host "Package only. Installation skipped."
} else {
    Install-ObsPackage $ObsPath
    Write-Host "Installed: $ObsPath"
    Write-Host "Start OBS Studio to test Live Music Cutter."
}
