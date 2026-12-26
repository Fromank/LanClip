param([Parameter(Mandatory)][string]$Version,[Parameter(Mandatory)][int]$Code,
      [Parameter(Mandatory)][string]$Notes,[string]$Directory="out")
$ErrorActionPreference="Stop"
Set-Location $PSScriptRoot
$keyPath=Join-Path $env:LOCALAPPDATA "LanClipBuild\release-key.xml"
$private=Import-Clixml -LiteralPath $keyPath
$rsa=[Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportPkcs8PrivateKey([Convert]::FromBase64String([Net.NetworkCredential]::new("",$private).Password),[ref]$null)
    if([Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne (Get-Content android/public/release.pub -Raw).Trim()){throw "Wrong release identity"}
    $info=[ordered]@{version=$Version;code=$Code;notes=$Notes;exe=(Get-FileHash "$Directory/LanClip.exe").Hash;apk=(Get-FileHash "$Directory/LanClip.apk").Hash}
    $data=[Text.Encoding]::UTF8.GetBytes(($info|ConvertTo-Json -Compress))
    $signature=$rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    @{data=[Convert]::ToBase64String($data);signature=[Convert]::ToBase64String($signature)}|ConvertTo-Json -Compress|Set-Content -LiteralPath "$Directory/update.json" -Encoding ascii
}finally{$rsa.Dispose()}
