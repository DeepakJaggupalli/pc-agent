plugins { id("com.android.application") }

val key: String? = System.getenv("KEYSTORE")

android {
    namespace = "app.phoneagent"
    compileSdk = 36
    defaultConfig {
        applicationId = "app.phoneagent"
        minSdk = 21
        targetSdk = 36
        versionCode = (System.getenv("VERSION_CODE") ?: "1").toInt()
        versionName = System.getenv("VERSION_NAME") ?: "1.0.0"
    }
    signingConfigs {
        if (key != null) create("own") {
            storeFile = file(key)
            storePassword = System.getenv("KEYSTORE_PASSWORD")
            keyAlias = "phoneagent"
            keyPassword = System.getenv("KEYSTORE_PASSWORD")
        }
    }
    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
            signingConfig = signingConfigs.getByName(if (key != null) "own" else "debug")
        }
        // The same app as the release, plus a door for the automatic tests. It is never published.
        create("check") {
            initWith(getByName("release"))
            matchingFallbacks += "release"
            signingConfig = signingConfigs.getByName("debug")
        }
    }
    lint {
        abortOnError = true
        error += listOf("NewApi", "InlinedApi")
        disable += listOf("GradleDependency", "AndroidGradlePluginVersion", "OldTargetApi")
    }
    testOptions { unitTests { isReturnDefaultValues = true; all { it.testLogging { showStandardStreams = true; setExceptionFormat("full") } } } }
    dependenciesInfo { includeInApk = false }
    packaging { resources.excludes += listOf("META-INF/**", "kotlin/**", "**.bin") }
}

dependencies {
    compileOnly("androidx.annotation:annotation:1.9.1")
    testImplementation("junit:junit:4.13.2")
}
