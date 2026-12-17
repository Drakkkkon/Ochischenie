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
        versionCode = 7
        versionName = "1.2.1"
    }

    // Подпись делается после сборки, в .github/workflows/build.yml (ротация ключа требует apksigner).
    // Ключи приходят из GitHub Secrets, в репозитории их нет.
    buildTypes {
        release {
            isMinifyEnabled = false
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
