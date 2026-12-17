$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path artifacts/native-test/HostDesk.App.exe).Path
$unsigned = (Resolve-Path artifacts/installer-upgrade.msi).Path
$package = Join-Path $PWD 'artifacts/smoke-fixture.msi'
Copy-Item -LiteralPath $unsigned -Destination $package
$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=HostDesk CI Fixture' -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddHours(6)
$root = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root','CurrentUser')
$publisher = [System.Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher','CurrentUser')
try {
    $root.Open('ReadWrite')
    $publisher.Open('ReadWrite')
    $root.Add($certificate)
    $publisher.Add($certificate)
    foreach ($file in @($exe,$package)) {
        $signature = Set-AuthenticodeSignature -LiteralPath $file -Certificate $certificate -HashAlgorithm SHA256
        if ($signature.Status -ne 'Valid') { throw "Test signature failed: $($signature.Status)" }
    }
    $env:HOSTDESK_SMOKE_SIGNED = $package
    $env:HOSTDESK_SMOKE_UNSIGNED = $unsigned
    $process = Start-Process -FilePath $exe -PassThru
    if (!$process.WaitForExit(90000)) {
        $process.Kill()
        throw 'Signed update validation timed out'
    }
    if ($process.ExitCode -ne 0) {
        if (Test-Path 'artifacts/smoke/update-error.txt') {
            Write-Host "::error::$(Get-Content artifacts/smoke/update-error.txt -TotalCount 1)"
        }
        throw 'Signed update validation failed'
    }
}
finally {
    $env:HOSTDESK_SMOKE_SIGNED = $null
    $env:HOSTDESK_SMOKE_UNSIGNED = $null
    $publisher.Remove($certificate)
    $root.Remove($certificate)
    $publisher.Dispose()
    $root.Dispose()
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)"
    $certificate.Dispose()
    Remove-Item -LiteralPath $package
}
