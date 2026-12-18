# Builds the Sesway MSI: an English package with the Ukrainian build embedded as language
# transform 1058. Windows applies an embedded transform named after the system language on its
# own, so the wizard speaks Ukrainian on Ukrainian Windows and English elsewhere. To force a
# language: msiexec /i Sesway.msi TRANSFORMS=:1058
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Publish,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$source = 'src/Sesway.Installer'
$work = Join-Path ([IO.Path]::GetTempPath()) "sesway-msi-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
# Both builds share one ProductCode so the transform changes only texts and ProductLanguage.
$productCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()

function Invoke-WixBuild([string]$Culture,[int]$Language,[string]$Path) {
    wix build "$source/Package.wxs" -arch x64 -ext WixToolset.UI.wixext -culture $Culture -loc "$source/Package.$($Culture.ToLowerInvariant()).wxl" `
        -d "Version=$Version" -d "Publish=$Publish" -d "ProductCode=$productCode" -d "Language=$Language" -o $Path 2>&1 | ForEach-Object {
        Write-Host $_
        if ($_ -match 'error (WIX|ICE)') { Write-Host "::error::$_" }
    }
    if ($LASTEXITCODE) { throw "WiX failed for $Culture" }
}
. "$PSScriptRoot/msi.ps1"

try {
    $english = Join-Path $work 'en-US.msi'
    $ukrainian = Join-Path $work 'uk-UA.msi'
    $transform = Join-Path $work '1058.mst'
    Invoke-WixBuild 'en-US' 1033 $english
    Invoke-WixBuild 'uk-UA' 1058 $ukrainian

    [SeswayMsi]::CreateTransform($english, $ukrainian, $transform)
    [SeswayMsi]::EmbedLanguageTransform($english, $transform, '1058', 'x64;1033', 'x64;1033,1058')

    Move-Item -Force $english $Output
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
