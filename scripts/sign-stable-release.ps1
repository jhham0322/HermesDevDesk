[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidateSet('Original','Server')][string]$Publisher,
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
if ([version]$Version -le [version]'0.8.94' -and $Publisher -ne 'Original') {
    throw 'The v0.8.94 bridge and earlier releases require the original publisher'
}
if ($Publisher -eq 'Original') {
    $keyName='HermesDevDesk.StableRelease.RSA3072.v1'
    $pinFile='docs/stable-release-publisher-public.pem'
    $fingerprint='C9BA5422BDF091CE4487A7A8A0A4DABF4D5A7C60F6E47B83DA91061F731452A6'
} else {
    $keyName='HermesDevDesk.StableRelease.Server.RSA3072.v1'
    $pinFile='docs/stable-release-server-public.pem'
    $fingerprint='58317B64EAA6CE16D41E6271A86FB8791FB7A0B82B63EF1AD95813C2057C1AD1'
}
$pinPath = Join-Path (Split-Path $PSScriptRoot -Parent) $pinFile
$pub=[Security.Cryptography.RSA]::Create()
$key=$null; $rsa=$null; $stream=$null
try{
    $pub.ImportFromPem([IO.File]::ReadAllText($pinPath))
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pub.ExportSubjectPublicKeyInfo())) -cne $fingerprint) {
        throw 'The public pin does not match the selected publisher fingerprint'
    }
    $key=[Security.Cryptography.CngKey]::Open($keyName,[Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider)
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
