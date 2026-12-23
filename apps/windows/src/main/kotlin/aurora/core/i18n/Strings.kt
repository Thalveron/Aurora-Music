package aurora.core.i18n

import aurora.features.library.*

internal object L {
    var language: Language = Language.CHINESE
    val chinese: Boolean
        get() = language == Language.CHINESE ||
            language == Language.TRADITIONAL_TW ||
            language == Language.TRADITIONAL_HK
}

internal fun tr(zh: String, en: String): String =
    lookupString(en) ?: if (L.chinese) zh else en
