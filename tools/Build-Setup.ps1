# Builds AppWindowManager-Setup.exe the way the Build workflow does, into the release folder: the app and the updater
# service, published self-contained and zipped, carried inside the installer. Pass -Version to stamp one; local builds
# are 1.0.0. The updater can only download releases from the private repository with a token: pass -UpdateToken, or
# without one it installs fine but can't update.
param([string] $Version = '1.0.0', [string] $UpdateToken = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    Remove-Item package, installer -Recurse -Force -ErrorAction SilentlyContinue

    # The DLL that moves thumbnails inside Explorer: C++, built by Visual Studio's MSBuild (the C++ workload).
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $msbuild = & $vswhere -latest -prerelease -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
        -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuild) { throw "Building the taskbar DLL needs Visual Studio with the C++ workload." }
    # The updater's Native AOT build finds the C++ linker through Visual Studio's setup, which looks for vswhere on PATH.
    $env:PATH = "$(Split-Path $vswhere);$env:PATH"
    & $msbuild AppWindowManager.Taskbar/AppWindowManager.Taskbar.vcxproj -p:Configuration=Release -p:Platform=x64 -nologo -v:minimal
    if ($LASTEXITCODE) { throw 'Building the taskbar DLL failed.' }

    # Precompiled (ReadyToRun), so the app starts without compiling itself first.
    dotnet publish AppWindowManager --configuration Release --runtime win-x64 --self-contained --output package/app `
        -p:Version=$Version -p:PublishReadyToRun=true
    if ($LASTEXITCODE) { throw 'Publishing the app failed.' }
    if (-not (Test-Path package/app/AppWindowManager.Taskbar.dll)) { throw 'The taskbar DLL is missing from the package.' }
    dotnet publish AppWindowManager.Updater --configuration Release --output package/updater `
        -p:Version=$Version -p:UpdateToken=$UpdateToken
    if ($LASTEXITCODE) { throw 'Publishing the updater failed.' }
    if (-not $UpdateToken) { Write-Warning 'No -UpdateToken: this installer works, but its updater cannot download updates.' }
    Compress-Archive -Path package/app, package/updater -DestinationPath package/AppWindowManager.zip

    dotnet publish AppWindowManager.Installer --configuration Release --output installer `
        -p:Version=$Version -p:AppPackage="$root/package/AppWindowManager.zip"
    if ($LASTEXITCODE) { throw 'Publishing the installer failed.' }

    New-Item -ItemType Directory -Force release | Out-Null
    Copy-Item installer/AppWindowManager.Installer.exe release/AppWindowManager-Setup.exe -Force
    Write-Host "Made $root\release\AppWindowManager-Setup.exe"
}
finally {
    Pop-Location
}
