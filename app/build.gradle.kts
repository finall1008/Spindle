import java.util.Properties

plugins {
    alias(libs.plugins.androidApplication)
    alias(libs.plugins.composeCompiler)
    alias(libs.plugins.kotlinSerialization)
}

android {
    namespace = "top.finall.spindle"
    compileSdk {
        version = release(37) {
            minorApiLevel = 2
        }
    }
    buildToolsVersion = "37.0.0"

    defaultConfig {
        applicationId = "top.finall.spindle"
        minSdk = 33
        targetSdk = 37
        versionCode = 16
        versionName = "0.3.11"
    }

    // 正式签名，按优先级：
    // 1. CI：环境变量 RELEASE_STORE_FILE / RELEASE_STORE_PASSWORD / RELEASE_KEY_ALIAS / RELEASE_KEY_PASSWORD；
    // 2. 本地：根目录 keystore.properties 指向 jks，密码从 macOS 钥匙串读取。
    // 都没有时退回 debug 签名，方便本地调试。keystore.properties 与 jks 都不进仓库。
    val keystoreProps = Properties().apply {
        rootProject.file("keystore.properties").takeIf { it.isFile }?.inputStream()?.use { load(it) }
    }
    val env = { k: String -> providers.environmentVariable(k).orNull?.takeIf { it.isNotBlank() } }
    val keychainPassword: String? = keystoreProps.getProperty("keychainService")?.let { service ->
        providers.exec {
            commandLine("/usr/bin/security", "find-generic-password", "-s", service, "-a", keystoreProps.getProperty("keychainAccount"), "-w")
            isIgnoreExitValue = true
        }.standardOutput.asText.get().trim().ifEmpty { null }
    }
    val releaseStoreFile = env("RELEASE_STORE_FILE") ?: keystoreProps.getProperty("storeFile")
    val releaseStorePassword = env("RELEASE_STORE_PASSWORD") ?: keychainPassword
    val releaseKeyAlias = env("RELEASE_KEY_ALIAS") ?: keystoreProps.getProperty("keyAlias")
    val releaseKeyPassword = env("RELEASE_KEY_PASSWORD") ?: keychainPassword
    signingConfigs {
        if (releaseStoreFile != null && releaseStorePassword != null && releaseKeyAlias != null) {
            create("release") {
                storeFile = file(releaseStoreFile)
                storePassword = releaseStorePassword
                keyAlias = releaseKeyAlias
                keyPassword = releaseKeyPassword ?: releaseStorePassword
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }

    buildFeatures {
        compose = true
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}

kotlin {
    jvmToolchain(21)
}

dependencies {
    implementation(project(":TeakUI"))
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.process)
    implementation(libs.coroutines.android)
    implementation(libs.coroutines.guava)
    implementation(libs.media3.exoplayer)
    implementation(libs.media3.session)
    implementation(libs.media3.datasource.okhttp)
    implementation(libs.media3.database)
    implementation(libs.coil.compose)
    implementation(libs.coil.okhttp)
    implementation(libs.okhttp)
    implementation(libs.serialization.json)
    implementation(libs.work.runtime)
    implementation(libs.reorderable)

    testImplementation(libs.junit)
    testImplementation(libs.coroutines.test)
    testImplementation(libs.okhttp.mockwebserver)
}
