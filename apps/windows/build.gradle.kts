plugins {
    kotlin("jvm") version "2.1.21"
    kotlin("plugin.serialization") version "2.1.21"
    application
}

version = file("VERSION").readText().trim()
kotlin { jvmToolchain(21) }
dependencies {
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.8.0")
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.8.1")
    implementation("net.java.dev.jna:jna-platform-jpms:5.14.0")
    implementation("net.jthink:jaudiotagger:3.0.1")
    implementation("com.github.mwiede:jsch:0.2.18")
    implementation("io.github.dokar3:quickjs-kt:1.0.0-alpha13")
    implementation("org.jsoup:jsoup:1.18.3")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    testImplementation(kotlin("test-junit"))
    testImplementation("org.apache.sshd:sshd-core:2.14.0")
    testImplementation("org.apache.sshd:sshd-sftp:2.14.0")
    testImplementation("org.slf4j:slf4j-simple:2.0.16")
}
application { mainClass.set("aurora.core.app.MainKt") }
tasks.jar {
    archiveFileName.set("AuroraMusic.jar")
    manifest.attributes("Implementation-Version" to project.version)
    // Reproducible archive metadata: same class files must produce the same bytes.
    isPreserveFileTimestamps = false
    isReproducibleFileOrder = true
}
tasks.wrapper {
    gradleVersion = "8.9"
    distributionSha256Sum = "d725d707bfabd4dfdc958c624003b3c80accc03f7037b5122c4b1d0ef15cecab"
}
tasks.test {
    // Hardware-free by default: the native test sink consumes PCM without opening a device.
    // Explicitly pass -Paurora.audio.silent=0 only when a real-device test is intended.
    systemProperty("aurora.audio.silent", providers.gradleProperty("aurora.audio.silent").getOrElse("1"))
    val localMpv = file("../../.devtools/libmpv")
    if (localMpv.isDirectory) systemProperty("aurora.mpv", localMpv.absolutePath)
    maxHeapSize = "2g"
    // libmpv/native FFI and WASAPI globals are process-scoped. Keep classes in separate
    // JVMs so a stress class cannot strand a native switch test in the same process.
    forkEvery = 1
}
