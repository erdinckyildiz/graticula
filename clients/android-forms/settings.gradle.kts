pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}
dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}
rootProject.name = "graticula-android"
// What the two apps share, Graticula Forms (ADR-363) and Graticula Field (ADR-398).
include(":shared", ":app", ":field")
