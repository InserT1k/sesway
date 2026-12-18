param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected numeric SemVer' }
$publish = (Resolve-Path artifacts/app).Path
foreach ($file in 'Sesway.App.exe','wpfgfx_cor3.dll','WebView2Loader.dll','web\index.html','WebView2Runtime\msedgewebview2.exe','webview2-runtime.json') {
    if (!(Test-Path (Join-Path $publish $file) -PathType Leaf)) { throw "Package payload is missing $file." }
}
$mode = 'unsigned'
$store = $null
$cert = $null
function Invoke-SeswaySign([string]$File) {
    & $signTool sign /fd SHA256 /td SHA256 /tr $env:TIMESTAMP_URL /sha1 $cert.Thumbprint $File
    if ($LASTEXITCODE) { throw 'Signing failed' }
    & $signTool verify /pa $File
    if ($LASTEXITCODE) { throw 'Signature verification failed' }
}
try {
    if ($env:SESWAY_PFX) {
        if (!$env:TIMESTAMP_URL) { throw 'Missing timestamp URL' }
        $signTool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
        $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            [Convert]::FromBase64String($env:SESWAY_PFX), $env:SESWAY_PFX_PASSWORD,
            [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet)
        $env:SESWAY_PFX = $null
        $env:SESWAY_PFX_PASSWORD = $null
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My','CurrentUser')
        $store.Open('ReadWrite')
        $store.Add($cert)
        Invoke-SeswaySign "$publish/Sesway.App.exe"
        $mode = 'signed'
    }
    $name = "artifacts/Sesway-$Version-win-x64-$mode"
    @{ version=$Version; signature=$mode } | ConvertTo-Json | Set-Content "$publish/web/build.json" -Encoding utf8
    node scripts/check-package.mjs $publish
    if ($LASTEXITCODE) { throw 'Package inventory check failed.' }
    wix build src/Sesway.Installer/Package.wxs -arch x64 -ext WixToolset.UI.wixext -d "Version=$Version" -d "Publish=$publish" -o "$name.msi" 2>&1 | ForEach-Object {
        Write-Host $_
        if ($_ -match 'error (WIX|ICE)') { Write-Host "::error::$_" }
    }
    if ($LASTEXITCODE) { throw 'WiX failed' }
    if ($cert) { Invoke-SeswaySign "$name.msi" }
    $level = [IO.Compression.CompressionLevel]::Optimal
    $small = "$name-system-webview2.zip"
    $manifest = Get-Content 'artifacts/audit/files.json' -Raw | ConvertFrom-Json
    $base = @($manifest | Where-Object { $_.path -notlike 'WebView2Runtime/*' -and $_.path -ne 'webview2-runtime.json' })
    foreach ($zip in "$name.zip",$small) {
        $expected = if ($zip -eq $small) { $base } else { $manifest }
        $archive = [IO.Compression.ZipFile]::Open([IO.Path]::GetFullPath($zip),'Create')
        try {
            foreach ($file in $expected) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $publish $file.path),$file.path,$level)
            }
        } finally { $archive.Dispose() }
        $archive = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($zip))
        try {
            if ($archive.Entries.Count -ne $expected.Count) { throw 'Unexpected portable ZIP file count.' }
            foreach ($file in $expected) {
                $entry = $archive.GetEntry($file.path)
                if (!$entry -or $entry.Length -ne $file.bytes) { throw "Incorrect ZIP entry $($file.path)" }
                $stream = $entry.Open()
                try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                finally { $stream.Dispose() }
                if ($hash -ne $file.sha256) { throw "Incorrect ZIP digest for $($file.path)" }
            }
        } finally { $archive.Dispose() }
    }
    foreach ($file in "$name.zip",$small,"$name.msi") {
        $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash
        "$sha  $(Split-Path -Leaf $file)" >> 'artifacts/audit/SHA256SUMS.txt'
    }
    "small=$small" >> $env:GITHUB_OUTPUT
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
