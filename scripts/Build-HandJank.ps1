param(
    [switch] $Install,
    [string] $InstalledHandBrake = (Join-Path $env:ProgramFiles 'HandBrake')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$installedExe = Get-Item -LiteralPath (Join-Path $InstalledHandBrake 'HandBrake.exe')
$nativeLibrary = Get-Item -LiteralPath (Join-Path $InstalledHandBrake 'hb.dll')
if ($installedExe.VersionInfo.FileVersion -ne '1.11.2.0') {
    throw 'HandJank needs the native library from HandBrake 1.11.2 for this build.'
}

# Launch precompiled binaries from local application storage. Preserve the existing
# development build on machines without a per-user install.
$destination = Join-Path $env:LOCALAPPDATA 'Programs\HandJank'
$exe = Join-Path $destination 'HandJank.exe'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'HandJank.lnk'
$windowsShell = New-Object -ComObject WScript.Shell
$shortcut = $windowsShell.CreateShortcut($link)
$alternate = Join-Path $destination 'Current\HandJank.exe'
if ($Install -or $shortcut.TargetPath -in @($exe, $alternate)) {
    # Leave the open instance and its worker assemblies intact during an update.
    $running = @(Get-Process -Name HandJank -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
    if ($shortcut.TargetPath -eq $alternate -and $alternate -notin $running) {
        $exe = $alternate
    } elseif ($exe -in $running) {
        if ($alternate -in $running) {
            throw 'Both installed builds are running. Close one before updating HandJank.'
        }
        $exe = $alternate
    }
    $destination = Split-Path -Parent $exe
    $project = Join-Path $repo 'win/CS/HandBrakeWPF/HandBrakeWPF.csproj'
    dotnet publish $project -c Release -r win-x64 --self-contained false --nologo -o $destination -p:PublishReadyToRun=true -p:OutputPath=bin/StartupR2R/ -p:NuGetLockFilePath=obj/HandJank.Publish.lock.json
    if ($LASTEXITCODE -ne 0) {
        throw "HandJank publish failed with exit code $LASTEXITCODE."
    }
    Copy-Item -LiteralPath $nativeLibrary.FullName -Destination (Join-Path $destination 'hb.dll')
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $destination
    $shortcut.IconLocation = (Join-Path $destination 'HandJank.ico') + ',0'
    $shortcut.Save()
    Write-Output $exe
    return
}

dotnet build (Join-Path $repo 'win/CS/HandBrake.sln') -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    throw "HandJank build failed with exit code $LASTEXITCODE."
}

$output = Join-Path $repo 'win/CS/HandBrakeWPF/bin/Release'
Copy-Item -LiteralPath $nativeLibrary.FullName -Destination (Join-Path $output 'hb.dll')
Write-Output (Join-Path $output 'HandJank.exe')
