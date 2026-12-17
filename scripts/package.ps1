param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected numeric SemVer' }
$publish = (Resolve-Path artifacts/app).Path
foreach ($file in 'HostDesk.App.exe','coreclr.dll','hostfxr.dll','WebView2Runtime\msedgewebview2.exe','webview2-runtime.json') {
    if (!(Test-Path (Join-Path $publish $file) -PathType Leaf)) { throw "Package payload is missing $file." }
}
$mode = 'unsigned'
$store = $null
$cert = $null
function Invoke-HostDeskSign([string]$File) {
    & $signTool sign /fd SHA256 /td SHA256 /tr $env:TIMESTAMP_URL /sha1 $cert.Thumbprint $File
    if ($LASTEXITCODE) { throw 'Signing failed' }
    & $signTool verify /pa $File
    if ($LASTEXITCODE) { throw 'Signature verification failed' }
}
try {
    if ($env:HOSTDESK_PFX) {
        if (!$env:TIMESTAMP_URL) { throw 'Missing timestamp URL' }
        $signTool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
        $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            [Convert]::FromBase64String($env:HOSTDESK_PFX), $env:HOSTDESK_PFX_PASSWORD,
            [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet)
        $env:HOSTDESK_PFX = $null
        $env:HOSTDESK_PFX_PASSWORD = $null
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My','CurrentUser')
        $store.Open('ReadWrite')
        $store.Add($cert)
        Invoke-HostDeskSign "$publish/HostDesk.App.exe"
        $mode = 'signed'
    }
    $name = "artifacts/HostDesk-$Version-win-x64-$mode"
    @{ version=$Version; signature=$mode } | ConvertTo-Json | Set-Content "$publish/web/build.json" -Encoding utf8
    wix build src/HostDesk.Installer/Package.wxs -arch x64 -d "Version=$Version" -d "Publish=$publish" -o "$name.msi" 2>&1 | ForEach-Object {
        Write-Host $_
        if ($_ -match 'error (WIX|ICE)') { Write-Host "::error::$_" }
    }
    if ($LASTEXITCODE) { throw 'WiX failed' }
    if ($cert) { Invoke-HostDeskSign "$name.msi" }
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,[IO.Path]::GetFullPath("$name.zip"),
    [IO.Compression.CompressionLevel]::Fastest,$false)
$archive = [IO.Compression.ZipFile]::OpenRead("$name.zip")
try {
    foreach ($entry in 'HostDesk.App.exe','coreclr.dll','hostfxr.dll','WebView2Runtime/msedgewebview2.exe','licenses/dotnet-license.txt','licenses/windows-desktop-license.txt') {
        if (!$archive.GetEntry($entry)) { throw "Portable ZIP is missing $entry." }
    }
}
finally { $archive.Dispose() }
    "mode=$mode" >> $env:GITHUB_OUTPUT
    "zip=$name.zip" >> $env:GITHUB_OUTPUT
    "msi=$name.msi" >> $env:GITHUB_OUTPUT
}
finally {
    if ($store) {
        $store.Remove($cert)
        $store.Dispose()
    }
    if ($cert) { $cert.Dispose() }
}
