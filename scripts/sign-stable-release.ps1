[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Installer
)
$ErrorActionPreference='Stop'
$path=(Resolve-Path -LiteralPath $Installer).Path
$asset="HermesDevDesk-$Version-win-x64-Setup.exe"
if ([IO.Path]::GetFileName($path) -cne $asset) { throw 'Installer name differs from requested version' }
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -ne "$Version.0") { throw 'Installer version differs from requested version' }
foreach($name in @("$path.manifest.json","$path.manifest.sig")){
    if (Test-Path -LiteralPath $name) { throw 'Manifest or signature already exists; preserve it and verify instead' }
}
$pinPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'docs/stable-release-publisher-public.pem'
$pub=[Security.Cryptography.RSA]::Create()
$key=$null; $rsa=$null; $stream=$null
try{
    $pub.ImportFromPem([IO.File]::ReadAllText($pinPath))
    $key=[Security.Cryptography.CngKey]::Open('HermesDevDesk.StableRelease.RSA3072.v1',[Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider)
    $rsa=[Security.Cryptography.RSACng]::new($key)
    if ($rsa.KeySize -lt 3072 -or $key.ExportPolicy -ne [Security.Cryptography.CngExportPolicies]::None -or
        [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne [Convert]::ToBase64String($pub.ExportSubjectPublicKeyInfo())) {
        throw 'Signing key does not match the pinned release key'
    }
    $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
    $body=[ordered]@{purpose='HermesDevDesk stable installer v1';repository='jhham0322/HermesDevDesk';version=$Version;asset=$asset;bytes=$stream.Length;sha256=$digest}
    $data=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Compress))
    $sign=$rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
    if (!$pub.VerifyData($data,$sign,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)) {throw 'Signature verification failed'}
    foreach ($item in @(@{name="$path.manifest.json";data=$data},@{name="$path.manifest.sig";data=$sign})){
        $to=[IO.File]::Open($item.name,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$to.Write($item.data,0,$item.data.Length)}finally{$to.Dispose()}
    }
    [pscustomobject]@{asset=$asset;bytes=$stream.Length;sha256=$digest;signatureVerified=$true} | ConvertTo-Json -Compress
}finally{
    if($stream){$stream.Dispose()}
    if($rsa){$rsa.Dispose()}
    if($key){$key.Dispose()}
    $pub.Dispose()
}
