plugins { id("com.android.application") version "9.3.3" }
android {
    namespace="cn.lanclip"
    compileSdk { version=release(37) }
    defaultConfig {
        applicationId="cn.lanclip"
        minSdk=33
        targetSdk=36
        versionCode=9
        versionName="1.8.2"
    }
    sourceSets.getByName("main").assets.srcDir("../public")
    compileOptions {
        sourceCompatibility=JavaVersion.VERSION_11
        targetCompatibility=JavaVersion.VERSION_11
    }
}
dependencies {
    implementation("androidx.collection:collection:1.1.0")
    implementation("androidx.annotation:annotation:1.9.1")
    implementation(fileTree("libs") { include("*.aar","*.jar") })
    implementation("androidx.core:core:1.18.0")
}


