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
// `:fill` is the form filled in, its questions, rules and outbox, which both apps do (ADR-399).
include(":shared", ":fill", ":app", ":field")
