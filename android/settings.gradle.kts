// The second address is Google's copy of Maven Central, which turns builds on GitHub away when there are too many.
pluginManagement {
    repositories { google(); maven("https://maven-central.storage-download.googleapis.com/maven2/"); mavenCentral(); gradlePluginPortal() }
    plugins {
        id("com.android.application") version "9.5.3"
        id("org.jetbrains.kotlin.plugin.compose") version "2.2.10"
    }
}
dependencyResolutionManagement { repositories { google(); maven("https://maven-central.storage-download.googleapis.com/maven2/"); mavenCentral() } }
rootProject.name = "PhoneAgent"
include(":app", ":samples")
