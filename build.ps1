param([switch]$Online)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:NUGET_PACKAGES="$PSScriptRoot\.tools\packages"
$env:JAVA_HOME='D:\Program Files\Android\Android Studio\jbr'
$env:Path="$env:JAVA_HOME\bin;$env:DOTNET_ROOT;$env:Path"
$bt='D:\Android sdk\build-tools\36.0.0'
function Assert-BuildSuccess([string]$stage) {
    if ($LASTEXITCODE -ne 0) {throw "$stage failed ($LASTEXITCODE)"}
}
New-Item -ItemType Directory -Force out | Out-Null
dotnet publish pc -c Release -o out -p:NuGetAudit=false
Assert-BuildSuccess 'Windows'
Copy-Item -LiteralPath pc/LanClip.ico -Destination out/LanClip.ico -Force
Push-Location android
try {
    ./deps.ps1
    & "$bt\aidl.exe" '-Iapp\src\main\aidl' '-oapp\src\main\java' 'app\src\main\aidl\cn\lanclip\IReader.aidl'
    Assert-BuildSuccess 'AIDL'
    $options=@('--max-workers=2')
    if(!$Online){$options+='--offline'}
    ./gradlew.bat assembleRelease @options
    Assert-BuildSuccess 'Android'
}finally{ Pop-Location }

# Keep the app signing identity outside the shared build folder; password protected by current-user DPAPI.
$sign=Join-Path $env:LOCALAPPDATA 'LanClipBuild'
New-Item -ItemType Directory -Force -Path $sign | Out-Null
$key=Join-Path $sign 'lanclip.jks'
$pwdFile=Join-Path $sign 'signing.xml'
if(!(Test-Path $pwdFile) -and !(Test-Path $key)){
    $random=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    ConvertTo-SecureString -String $random -AsPlainText -Force | Export-Clixml -LiteralPath $pwdFile
}
$env:LANCLIP_PASS=[Net.NetworkCredential]::new('',(Import-Clixml -LiteralPath $pwdFile)).Password
try{
    if(!(Test-Path $key)){
        keytool.exe -genkeypair -alias lanclip -keystore $key -storepass:env LANCLIP_PASS -keypass:env LANCLIP_PASS -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=LanClip Local'
        Assert-BuildSuccess 'Key generation'
    }
    & "$bt\apksigner.bat" sign --ks $key --ks-pass env:LANCLIP_PASS --v4-signing-enabled false --out out/LanClip.apk android/app/build/outputs/apk/release/app-release-unsigned.apk
    Assert-BuildSuccess 'APK signing'
    & "$bt\apksigner.bat" verify --verbose --print-certs out/LanClip.apk
    Assert-BuildSuccess 'APK verification'
}finally{ Remove-Item Env:LANCLIP_PASS }
$hashes=Get-FileHash out/LanClip.exe,out/LanClip.apk,out/LanClip.ico
$hashes | ForEach-Object { "$($_.Hash)  $(Split-Path -Leaf $_.Path)" } | Set-Content -LiteralPath out/SHA256.txt -Encoding ascii
$hashes | Format-Table -AutoSize
