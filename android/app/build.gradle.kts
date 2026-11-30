plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }
android {
    namespace = "io.github.chuansheng.companion"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    defaultConfig { applicationId = "io.github.chuansheng.companion"; minSdk = 26; targetSdk = 36; versionCode = 9; versionName = "0.8.0-local" }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
}
kotlin { compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }
dependencies { testImplementation("junit:junit:4.13.2"); testImplementation("org.json:json:20250517") }
