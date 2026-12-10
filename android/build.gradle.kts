plugins {
    alias(libs.plugins.android.application) apply false
    // Declared here so built-in Kotlin compiles with this Kotlin version rather than AGP's default.
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.kotlin.serialization) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.detekt) apply false
    alias(libs.plugins.roborazzi) apply false
    alias(libs.plugins.kover) apply false
}

// Detekt on every module, one config, no baseline: any finding fails the build.
subprojects {
    apply(plugin = "io.gitlab.arturbosch.detekt")

    extensions.configure<io.gitlab.arturbosch.detekt.extensions.DetektExtension> {
        config.setFrom(rootProject.files("config/detekt/detekt.yml"))
        buildUponDefaultConfig = true
        autoCorrect = false
        parallel = true
    }

    dependencies {
        add("detektPlugins", rootProject.libs.detekt.formatting)
        add("detektPlugins", rootProject.libs.detekt.compose.rules)
    }

    tasks.withType<io.gitlab.arturbosch.detekt.Detekt>().configureEach {
        jvmTarget = "17"
        exclude { "/build/" in it.file.invariantSeparatorsPath }
        reports {
            html.required.set(true)
            xml.required.set(false)
            sarif.required.set(false)
            txt.required.set(false)
            md.required.set(false)
        }
    }
}

val Project.libs: org.gradle.accessors.dm.LibrariesForLibs
    get() = the()

tasks.register("qualityCheck") {
    group = "verification"
    description = "Runs detekt, Android lint and the unit tests, compares the screenshots against their baselines, " +
        "and checks the line coverage floor."
    // verifyRoborazziDebug and the Kover tasks use the same unit test task, so the tests still run once.
    dependsOn(
        ":app:detekt",
        ":app:lintDebug",
        ":app:testDebugUnitTest",
        ":app:verifyRoborazziDebug",
        ":app:koverXmlReportDebug",
        ":app:koverVerifyDebug",
    )
}
