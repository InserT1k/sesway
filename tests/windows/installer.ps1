param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$package = (Get-ChildItem "artifacts/HostDesk-$Version-win-x64-*.msi" | Select-Object -First 1).FullName
$installed = Join-Path $env:ProgramFiles 'HostDesk'
if (!$package -or (Test-Path $installed)) { throw 'Expected a clean Windows runner and a built MSI.' }

function Invoke-Installer([string]$Operation,[string]$Path,[string]$Name,[string]$Properties = '') {
    $log = Join-Path $PWD "artifacts/smoke/$Name.log"
    $arguments = "$Operation ""$Path"" /qn /norestart /l*v ""$log"" $Properties"
    $process = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -Wait -PassThru -ArgumentList $arguments
    if ($process.ExitCode -ne 0) { throw "Windows Installer step $Name failed ($($process.ExitCode))." }
}
$remove = $package
try {
    Invoke-Installer '/i' $package 'install'
    if (!(Test-Path "$installed\HostDesk.App.exe")) { throw 'The installed executable is missing.' }
    $shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\HostDesk.lnk'
    if (!(Test-Path $shortcut)) { throw 'The default Start Menu shortcut is missing.' }
    $v = [Version]$Version
    if ($v.Build -lt 65535) {
        $nextVersion = "$($v.Major).$($v.Minor).$($v.Build + 1)"
        $upgrade = Join-Path $PWD 'artifacts/installer-upgrade.msi'
        $publish = (Resolve-Path artifacts/app).Path
        wix build src/HostDesk.Installer/Package.wxs -arch x64 -d "Version=$nextVersion" -d "Publish=$publish" -o $upgrade
        if ($LASTEXITCODE) { throw 'Could not build upgrade package.' }
        Invoke-Installer '/i' $upgrade 'upgrade' 'NOSHORTCUT=1'
        $remove = $upgrade
        if (!(Test-Path "$installed\HostDesk.App.exe")) { throw 'The upgraded executable is missing.' }
        if (Test-Path $shortcut) { throw 'The NOSHORTCUT property was ignored.' }
    }
}
finally {
    if (Test-Path "$installed\HostDesk.App.exe") { Invoke-Installer '/x' $remove 'uninstall' }
}
if (Test-Path "$installed\HostDesk.App.exe") { throw 'Uninstall left the executable installed.' }
