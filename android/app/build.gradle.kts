import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
    alias(libs.plugins.ksp)
    alias(libs.plugins.roborazzi)
    alias(libs.plugins.kover)
}

kotlin {
    explicitApi()
    compilerOptions {
        allWarningsAsErrors.set(true)
    }
}

// Room writes each database version's schema here, in git, so a migration between two versions can be tested.
ksp {
    arg("room.schemaLocation", layout.projectDirectory.dir("schemas").asFile.path)
}

// The samples the desktop's tests write: tests/fixtures at the repository root.
val fixtures: File = rootProject.projectDir.resolve("../tests/fixtures").canonicalFile
val manifest: File = file("src/main/AndroidManifest.xml")
val versions: File = rootProject.file("gradle/libs.versions.toml")

// The thresholds the server judges watch-together members by, which PartyRules.kt copies.
val partyRules: File = rootProject.projectDir.resolve("../src/ReelCabin.Core/Party/PartyRules.cs").canonicalFile

// Empty when the file is absent.
fun readProperties(file: RegularFile): Properties = Properties().apply {
    providers.fileContents(file).asText.orNull?.let { load(it.reader()) }
}

// In a file of its own so scripts/release-android.ps1 can raise both numbers.
val appVersion: Properties = readProperties(layout.projectDirectory.file("version.properties"))
val versionFileHelp = "android/app/version.properties needs a versionCode=<n> line and a versionName=<x.y.z> line."
val appVersionCode: Int = requireNotNull(appVersion.getProperty("versionCode")?.trim()?.toIntOrNull()) { versionFileHelp }
val appVersionName: String = requireNotNull(appVersion.getProperty("versionName")?.trim()?.takeIf { it.isNotEmpty() }) {
    versionFileHelp
}

// The release key: four values from android/local.properties, which git ignores, each overridden by an environment
// variable of the same name. A blank variable counts as unset. The keystore stays with its owner, outside the
// repository.
val signingKeys = listOf("RELEASE_KEYSTORE_PATH", "RELEASE_STORE_PASSWORD", "RELEASE_KEY_ALIAS", "RELEASE_KEY_PASSWORD")
val localProperties: Properties = readProperties(rootProject.layout.projectDirectory.file("local.properties"))
val signing: Map<String, String> = signingKeys.mapNotNull { key ->
    val fromEnvironment = providers.environmentVariable(key).orNull?.takeIf { it.isNotBlank() }
    (fromEnvironment ?: localProperties.getProperty(key)?.takeIf { it.isNotBlank() })?.let { key to it }
}.toMap()

// The ABIs a phone runs. Emulators run x86 and x86_64.
val phoneAbis = setOf("arm64-v8a", "armeabi-v7a")

extensions.configure<com.android.build.api.dsl.ApplicationExtension> {
    namespace = "io.github.feluminais.reelcabin"
    compileSdk = libs.versions.android.compileSdk.get().toInt()

    defaultConfig {
        applicationId = "io.github.feluminais.reelcabin"
        minSdk = libs.versions.android.minSdk.get().toInt()
        targetSdk = libs.versions.android.targetSdk.get().toInt()
        versionCode = appVersionCode
        versionName = appVersionName
    }

    buildFeatures {
        compose = true
    }

    signingConfigs {
        if (signing.keys.containsAll(signingKeys)) {
            create("release") {
                storeFile = rootProject.file(signing.getValue("RELEASE_KEYSTORE_PATH"))
                storePassword = signing.getValue("RELEASE_STORE_PASSWORD")
                keyAlias = signing.getValue("RELEASE_KEY_ALIAS")
                keyPassword = signing.getValue("RELEASE_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        getByName("release") {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            // Without the release key there is no signing config here, and checkReleaseSigning stops the build.
            signingConfig = signingConfigs.findByName("release")
        }
        // The release build signed with the debug key, to check R8's output on a machine without the release key.
        // Its own application id keeps it from ever updating the real app.
        create("r8check") {
            initWith(getByName("release"))
            signingConfig = signingConfigs.getByName("debug")
            applicationIdSuffix = ".r8check"
            matchingFallbacks += "release"
            proguardFiles("r8check-rules.pro")
        }
    }

    // libmpv brings four ABIs, which make one APK about four times the size. Every build type makes one APK per ABI
    // and a universal one. The variant outputs below keep only those it ships.
    splits {
        abi {
            isEnable = true
            reset()
            include("arm64-v8a", "armeabi-v7a", "x86", "x86_64")
            isUniversalApk = true
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    packaging {
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
        }
        // Compose's one native library comes stripped already, and stripping it again needs an NDK this build doesn't use.
        jniLibs {
            keepDebugSymbols += "**/libandroidx.graphics.path.so"
        }
    }

    testOptions {
        unitTests {
            // core/Log.kt calls android.util.Log, which the JVM's stub jar would otherwise throw from.
            isReturnDefaultValues = true
            // Robolectric renders the screens with the app's own strings, themes and fonts.
            isIncludeAndroidResources = true
            all {
                it.systemProperty("reelcabin.fixtures", fixtures.path)
                it.inputs.dir(fixtures)
                // For the check that a target which enforces the local network ask declares it.
                it.systemProperty("reelcabin.manifest", manifest.path)
                it.systemProperty("reelcabin.versions", versions.path)
                it.inputs.file(manifest)
                it.inputs.file(versions)
                it.systemProperty("reelcabin.partyRules", partyRules.path)
                it.inputs.file(partyRules)
                // Screenshots drawn by the hardware renderer, as on a phone: Roborazzi warns that the default loses detail.
                it.systemProperty("robolectric.pixelCopyRenderMode", "hardware")
                // The generated screenshot tests draw natively. The hand-written ones do too, so all share one sandbox.
                it.systemProperty("robolectric.graphicsMode", "NATIVE")
            }
        }
    }

    lint {
        abortOnError = true
        warningsAsErrors = true
        checkDependencies = false
        disable += setOf(
            // Versions are pinned in libs.versions.toml, each with its reason. Moving one is a change of its own.
            "GradleDependency",
            "NewerVersionAvailable",
            "AndroidGradlePluginVersion",
            // targetSdk is the newest platform installed on the build machine; 37 needs that platform first.
            "OldTargetApi",
        )
    }
}

// Every @Preview becomes a screenshot test. recordRoborazziDebug writes the baselines into git, beside the tests, and
// verifyRoborazziDebug compares against them.
roborazzi {
    outputDir.set(layout.projectDirectory.dir("src/test/screenshots"))
    @OptIn(com.github.takahirom.roborazzi.ExperimentalRoborazziApi::class)
    generateComposePreviewRobolectricTests {
        enable = true
        packages = listOf("io.github.feluminais.reelcabin")
        robolectricConfig = mapOf("sdk" to "[36]", "qualifiers" to "RobolectricDeviceQualifiers.Pixel7")
    }
}

// Line coverage of the debug unit tests, screenshot tests included. qualityCheck writes the XML report to
// build/reports/kover/reportDebug.xml and fails under the floor.
kover {
    reports {
        filters {
            excludes {
                // Generated: Room's database and DAO, kotlinx.serialization's serializers, BuildConfig.
                classes("*_Impl", "*_Impl$*", "*$\$serializer", "*.BuildConfig")
                // Preview-only code: the screenshot tests run it, the app never does. The screens the previews draw
                // still count.
                annotatedBy("androidx.compose.ui.tooling.preview.Preview")
                classes(
                    "io.github.feluminais.reelcabin.ui.*PreviewsKt*",
                    "io.github.feluminais.reelcabin.ui.PreviewSamplesKt*",
                )
            }
        }
        variant("debug") {
            verify {
                // 2 points under the first measurement, 71.4% on 2026-12-10. Raise it as coverage grows.
                rule("Line coverage") {
                    minBound(69)
                }
            }
        }
    }
}

// Debug builds ship the universal APK, which emulators can run too. Release and r8check builds ship one APK per phone
// ABI, whichever task builds them (assembleRelease, assemble or build), so no APK with every ABI is ever released.
extensions.configure<com.android.build.api.variant.ApplicationAndroidComponentsExtension> {
    onVariants { variant ->
        val shipsUniversal = variant.buildType == "debug"
        variant.outputs.forEach { output ->
            val abi = output.filters
                .firstOrNull { it.filterType == com.android.build.api.variant.FilterConfiguration.FilterType.ABI }
                ?.identifier
            output.enabled.set(if (shipsUniversal) abi == null else abi in phoneAbis)
        }
    }
}

// A release build without the release key stops here rather than falling back to the debug key: an APK signed with
// another key can't update the installed app.
val checkReleaseSigning = tasks.register("checkReleaseSigning") {
    group = "verification"
    description = "Fails when a release signing value is missing."
    val missing = signingKeys - signing.keys
    val wanted = signingKeys
    doLast {
        if (missing.isNotEmpty()) {
            throw GradleException(
                "Release signing needs ${wanted.joinToString()} in android/local.properties or as environment " +
                    "variables of the same names. Missing: ${missing.joinToString()}.",
            )
        }
    }
}
tasks.named { it == "preReleaseBuild" }.configureEach { dependsOn(checkReleaseSigning) }

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.process)
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.ui.tooling.preview)
    implementation(libs.compose.material3)
    implementation(libs.compose.material.icons.extended)
    implementation(libs.androidx.navigation.compose)
    implementation(libs.coil.compose.core)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.kotlinx.serialization.json)
    implementation(libs.okhttp)
    implementation(libs.play.services.code.scanner)
    implementation(libs.bouncycastle.prov)
    implementation(libs.libmpv)
    implementation(libs.room.runtime)
    ksp(libs.room.compiler)
    debugImplementation(libs.compose.ui.tooling)
    // The empty activity the Compose test rule starts. Debug only, so the release manifest never declares it.
    debugImplementation(libs.compose.ui.test.manifest)

    testImplementation(platform(libs.compose.bom))
    testImplementation(libs.compose.ui.test.junit4)
    testImplementation(libs.robolectric)
    testImplementation(libs.roborazzi)
    testImplementation(libs.roborazzi.compose)
    testImplementation(libs.roborazzi.preview.scanner.support)
    testImplementation(libs.composable.preview.scanner)
    testImplementation(libs.junit)
    testImplementation(libs.kotlin.test.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.okhttp.mockwebserver)
    testImplementation(libs.okhttp.tls)
}
