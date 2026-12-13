param(
    [Parameter(Mandatory = $true)][string]$Package,
    [string]$KeyPath,
    [switch]$CreateKey,
    [string]$OutputPath
)

# Signs a .vsp package (RSA/SHA-256, PKCS#1) and writes <package>.vsp.sig.
# The server verifies it when Plugins.RequireSignedPackages=true.
# Usage:
#   .\tools\sign-plugin.ps1 -Package plugins\Foo.vsp -CreateKey
#   .\tools\sign-plugin.ps1 -Package plugins\Foo.vsp -KeyPath keys\vendor.xml
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
if (-not $KeyPath) { $KeyPath = Join-Path $root 'plugin-signing-key.xml' }
$KeyPath = [System.IO.Path]::GetFullPath($KeyPath)
if (-not $OutputPath) { $OutputPath = $Package + '.sig' }
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)

if (-not (Test-Path $Package)) { throw "Package not found: $Package" }

$keyDir = Split-Path -Parent $KeyPath
if ($keyDir -and -not (Test-Path $keyDir)) { New-Item -ItemType Directory -Force $keyDir | Out-Null }

if ($CreateKey -or -not (Test-Path $KeyPath)) {
    $rsaNew = [System.Security.Cryptography.RSA]::Create(2048)
    try {
        Set-Content -Path $KeyPath -Value $rsaNew.ToXmlString($true) -Encoding ASCII
        Set-Content -Path ($KeyPath + '.public.xml') -Value $rsaNew.ToXmlString($false) -Encoding ASCII
    }
    finally {
        $rsaNew.Dispose()
    }
    Write-Host "Created signing key: $KeyPath"
    Write-Host "Created public key:  $KeyPath.public.xml"
}

$rsa = [System.Security.Cryptography.RSA]::Create()
try {
    $rsa.FromXmlString((Get-Content $KeyPath -Raw))
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.IO.File]::ReadAllBytes((Resolve-Path $Package))
        $signature = $rsa.SignData($bytes, $sha)
    }
    finally {
        $sha.Dispose()
    }
}
finally {
    $rsa.Dispose()
}

Set-Content -Path $OutputPath -Value ([Convert]::ToBase64String($signature)) -Encoding ASCII
$hash = (Get-FileHash -Path $Package -Algorithm SHA256).Hash
Write-Host "Signed: $Package"
Write-Host "Signature: $OutputPath"
Write-Host "SHA-256: $hash"
Write-Host "Server config: Plugins.RequireSignedPackages=true, Plugins.SigningPublicKey=$KeyPath.public.xml"
