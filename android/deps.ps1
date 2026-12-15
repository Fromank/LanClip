$ErrorActionPreference="Stop"
$dir=Join-Path $PSScriptRoot "app/libs"
New-Item -ItemType Directory -Path $dir -Force | Out-Null
@("dev/rikka/shizuku/api/13.1.5/api-13.1.5.aar","dev/rikka/shizuku/provider/13.1.5/provider-13.1.5.aar","dev/rikka/shizuku/aidl/13.1.5/aidl-13.1.5.aar","dev/rikka/shizuku/shared/13.1.5/shared-13.1.5.aar","com/google/zxing/core/3.5.3/core-3.5.3.jar","com/squareup/okhttp3/okhttp/4.12.0/okhttp-4.12.0.jar","com/squareup/okio/okio-jvm/3.6.0/okio-jvm-3.6.0.jar") | ForEach-Object {
    $dest=Join-Path $dir (Split-Path $_ -Leaf)
    if(!(Test-Path $dest)){ Invoke-WebRequest "https://repo.maven.apache.org/maven2/$_" -OutFile $dest }
}
