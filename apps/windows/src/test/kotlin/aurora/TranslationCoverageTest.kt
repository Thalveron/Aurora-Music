package aurora

import java.io.File
import kotlin.test.Test
import kotlin.test.assertTrue
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Source-level gate: every literal resource key used on a UI call site must exist in all
 * non-Chinese/non-English locales. Dynamic Kotlin interpolation is excluded because it is
 * converted to a `%s`/`%d` template before reaching the resource table.
 */
class TranslationCoverageTest {
    private fun sourceDir(): File =
        listOf(File("src/main/kotlin/aurora"), File("desktop/src/main/kotlin/aurora"))
            .firstOrNull { it.isDirectory }
            ?: error("Kotlin source directory not found")

    @Test fun everyLiteralKeyUsedInUiCodeHasAllLocales() {
        val tr = Regex("""(?<![A-Za-z])tr\(\s*"((?:\\.|[^"\\])*)"\s*,\s*"((?:\\.|[^"\\])*)"\s*\)""", RegexOption.DOT_MATCHES_ALL)
        val t = Regex("""(?<![A-Za-z])t\(\s*"((?:\\.|[^"\\])*)"\s*\)""")
        val tf = Regex("""(?<![A-Za-z])tf\(\s*"((?:\\.|[^"\\])*)"\s*,\s*"((?:\\.|[^"\\])*)"\s*,""", RegexOption.DOT_MATCHES_ALL)
        val keys = linkedSetOf<String>()
        for (file in sourceDir().walkTopDown().filter { it.isFile && it.extension == "kt" }) {
            val text = file.readText()
            if (!text.lineSequence().any {
                val trimmed = it.trim()
                trimmed == "package aurora" || trimmed.startsWith("package aurora.core.") || trimmed.startsWith("package aurora.features.")
            }) continue
            tr.findAll(text).forEach { keys += it.groupValues[2] }
            t.findAll(text).forEach { keys += it.groupValues[1] }
            tf.findAll(text).forEach { keys += it.groupValues[2] }
        }
        val literal = keys.filterNot { it.contains('$') || it.contains('{') || it.length < 2 }
        val missing = mutableListOf<String>()
        for (language in Language.entries) {
            if (language == Language.CHINESE || language == Language.ENGLISH) continue
            for (key in literal) {
                if (!hasTranslation(language, key)) missing += "${language.code}: $key"
            }
        }
        assertTrue(
            missing.isEmpty(),
            "missing ${missing.size} translations:\n" + missing.take(120).joinToString("\n"),
        )
    }
}
