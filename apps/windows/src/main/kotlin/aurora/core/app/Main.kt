package aurora.core.app

import java.util.Locale

/**
 * Headless JVM backend entry point. The WinUI 3 client spawns this process with `--backend`
 * and exchanges newline-delimited JSON messages over stdin/stdout.
 */
fun main(args: Array<String>) {
    // Lock numeric formatting to '.' so frozen libmpv property/command strings
    // (volume / seek) never emit locale commas on European Windows systems,
    // while keeping Locale.Category.DISPLAY intact for UI language detection.
    Locale.setDefault(Locale.Category.FORMAT, Locale.US)
    backendMain()
}
