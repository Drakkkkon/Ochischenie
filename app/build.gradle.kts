plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "ru.drakkkkon.moeochistka"
    compileSdk = 34

    defaultConfig {
        applicationId = "ru.drakkkkon.moeochistka"
        minSdk = 26
        targetSdk = 34
        versionCode = 6
        versionName = "1.2.0"
    }

    signingConfigs {
        create("release") {
            storeFile = file("release.jks")
            storePassword = "a263e87fb45e34c0839e4ec4"
            keyAlias = "moe"
            keyPassword = "a263e87fb45e34c0839e4ec4"
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.getByName("release")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
    lint {
        abortOnError = false
        checkReleaseBuilds = false
    }
}

dependencies {
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20231013")
}
