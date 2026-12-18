param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$package = (Get-ChildItem "artifacts/Sesway-$Version-win-x64-*.msi" | Select-Object -First 1).FullName
$installed = Join-Path $env:ProgramFiles 'Sesway'
if (!$package -or (Test-Path $installed)) { throw 'Expected a clean Windows runner and a built MSI.' }

function Invoke-Installer([string]$Operation,[string]$Path,[string]$Name,[string]$Properties = '') {
    $log = Join-Path $PWD "artifacts/smoke/$Name.log"
    $arguments = "$Operation ""$Path"" /qn /norestart /l*v ""$log"" $Properties"
    $process = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -Wait -PassThru -ArgumentList $arguments
    if ($process.ExitCode -ne 0) { throw "Windows Installer step $Name failed ($($process.ExitCode))." }
}
function Assert-Language([string]$Expected) {
    $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64').OpenSubKey('Software\Sesway')
    $value = if ($key) { $key.GetValue('Language') }
    if ($value -ne $Expected) { throw "Installer language is '$value', expected '$Expected'." }
}
. "$PSScriptRoot/../../scripts/msi.ps1"
function Assert-PackageLayout([string]$Path) {
    $storage = [SeswayMsi]::Query($Path, "SELECT ``Name`` FROM ``_Storages`` WHERE ``Name``='1058'")
    if ($storage -ne '1058') { throw 'The Ukrainian language transform is not embedded.' }
    $text = [SeswayMsi]::Query($Path, "SELECT ``Description`` FROM ``ActionText`` WHERE ``Action``='InstallFiles'")
    if ($text -ne 'Copying new files') { throw "Progress text for InstallFiles is '$text'." }
    $text = [SeswayMsi]::Query($Path, "SELECT ``Description`` FROM ``ActionText`` WHERE ``Action``='InstallFiles'", ':1058')
    if ($text -ne 'Копіювання нових файлів') { throw "Ukrainian progress text for InstallFiles is '$text'." }
    $language = [SeswayMsi]::Query($Path, "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='ProductLanguage'", ':1058')
    if ($language -ne '1058') { throw "The Ukrainian transform sets ProductLanguage to '$language'." }
}
function Assert-BundledRuntimes {
    foreach ($file in 'Sesway.App.exe','wpfgfx_cor3.dll','WebView2Loader.dll','web\index.html','WebView2Runtime\msedgewebview2.exe') {
        if (!(Test-Path (Join-Path $installed $file) -PathType Leaf)) { throw "Installed payload is missing $file." }
    }
    $permissions = (Get-Acl "$installed\WebView2Runtime").GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    foreach ($sid in 'S-1-15-2-1','S-1-15-2-2') {
        $grant = $permissions | Where-Object {
            $_.IdentityReference.Value -eq $sid -and $_.AccessControlType -eq 'Allow' -and
            ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::ReadAndExecute) -eq
            [Security.AccessControl.FileSystemRights]::ReadAndExecute
        }
        if (!$grant) { throw "The installed renderer directory is missing read and execute access for $sid." }
    }
}
$remove = $package
try {
    Assert-PackageLayout $package
    Invoke-Installer '/i' $package 'install'
    Assert-BundledRuntimes
    Assert-Language 'auto'
    node scripts/check-package.mjs $installed installed
    if ($LASTEXITCODE) { throw 'MSI did not reproduce the audited payload.' }
    $shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Sesway.lnk'
    if (!(Test-Path $shortcut)) { throw 'The default Start Menu shortcut is missing.' }
    $v = [Version]$Version
    if ($v.Build -lt 65535) {
        $nextVersion = "$($v.Major).$($v.Minor).$($v.Build + 1)"
        $upgrade = Join-Path $PWD 'artifacts/installer-upgrade.msi'
        $publish = (Resolve-Path artifacts/app).Path
        ./scripts/build-msi.ps1 -Version $nextVersion -Publish $publish -Output $upgrade
        # The upgrade also applies the embedded Ukrainian transform, as Windows does on Ukrainian systems.
        Invoke-Installer '/i' $upgrade 'upgrade' 'NOSHORTCUT=1 LANGUAGE=en TRANSFORMS=:1058'
        $remove = $upgrade
        Assert-BundledRuntimes
        node scripts/check-package.mjs $installed installed
        if ($LASTEXITCODE) { throw 'The Ukrainian transform changed the installed payload.' }
        if (Test-Path $shortcut) { throw 'The NOSHORTCUT property was ignored.' }
        Assert-Language 'en'
    }
}
finally {
    if (Test-Path "$installed\Sesway.App.exe") { Invoke-Installer '/x' $remove 'uninstall' }
}
if (Test-Path "$installed\Sesway.App.exe") { throw 'Uninstall left the executable installed.' }
