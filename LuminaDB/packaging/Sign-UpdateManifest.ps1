# Creates a stable, version-bound checksum list and detached signature for GitHub Releases.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$CertificateThumbprint,
    [ValidatePattern('^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$')][string]$ReleaseVersion,
    [string]$Directory,
    [switch]$PrintPublicKey
)
$ErrorActionPreference = 'Stop'
$cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
$public = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
if ($null -eq $public) { throw 'Use an RSA release-signing certificate.' }
try {
    if ($public.KeySize -lt 2048 -or $public.KeySize -gt 4096) { throw 'Use a dedicated RSA key of 2048–4096 bits.' }
    $key = $public.ExportParameters($false)
    if ($PrintPublicKey) {
        '$env:LuminaUpdatePublicModulus = ''' + [Convert]::ToBase64String($key.Modulus) + ''''
        '$env:LuminaUpdatePublicExponent = ''' + [Convert]::ToBase64String($key.Exponent) + ''''
        return
    }
    if (-not $Directory -or -not $ReleaseVersion) { throw 'Supply -Directory and -ReleaseVersion when signing installers.' }
    $root = (Resolve-Path -LiteralPath $Directory).Path
    $names = @('LuminaDB-Setup.exe', 'LuminaDB-Setup-Win7-32bit.exe')
    $lines = @("# LuminaDB update $ReleaseVersion")
    foreach ($name in $names) {
        $installer = Join-Path $root $name
        $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($installer)
        if (([string]$version.ProductName).Trim() -cne 'LuminaDB' -or @($ReleaseVersion, "$ReleaseVersion.0") -notcontains ([string]$version.ProductVersion).Trim()) {
            throw "$name does not declare LuminaDB version $ReleaseVersion."
        }
        $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
        $lines += "$hash  $name"
    }
    $manifest = [Text.Encoding]::UTF8.GetBytes(($lines -join [string][char]10) + [char]10)
    $private = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
    if ($null -eq $private) { throw 'This certificate does not have a private key on this machine.' }
    try {
        $sig = $private.SignData($manifest, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        if (-not $public.VerifyData($manifest, $sig, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
            throw 'The signature did not verify against the release public key.'
        }
        [IO.File]::WriteAllBytes((Join-Path $root 'SHA256SUMS.txt'), $manifest)
        [IO.File]::WriteAllBytes((Join-Path $root 'SHA256SUMS.sig'), $sig)
        'Signed the checksums. Upload both installers, SHA256SUMS.txt and SHA256SUMS.sig to the matching stable GitHub release.'
    } finally { $private.Dispose() }
} finally { $public.Dispose() }
