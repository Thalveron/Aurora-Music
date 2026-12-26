package aurora.core.i18n

import kotlinx.serialization.json.Json
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Locale resources. English is the canonical key, so a key can never drift from its source
 * text and future Windows/macOS/Android clients can share the same table.
 *
 * Migrated screens call [t]; strings not migrated yet still use [tr] and therefore stay
 * English outside Chinese until their page is added here.
 */
internal object UiText {
    const val INTERFACE = "Interface"
    const val LANGUAGE = "Language"
    const val LANGUAGE_HINT = "Changes apply immediately"
    const val NICKNAME = "Nickname"
    const val NICKNAME_HINT = "Shown in the home greeting"
    const val NOT_SET = "Not set"
    const val SAVE_NICKNAME = "Save nickname"
    const val LAYOUT = "Layout"
    const val TITLE_ALIGNMENT = "Title alignment"
    const val SIDEBAR_AND_HOME = "Sidebar and home sections"
    const val SIDEBAR_AND_HOME_HINT = "Choose which pages and home sections are visible"
    const val COLLAPSE = "Collapse"
    const val CUSTOMISE = "Customise"
    const val SIDEBAR = "Sidebar"
    const val HOME_SECTIONS = "Home sections"
    const val DEFAULTS = "Defaults"
    const val RESTORE_TITLE = "Restore default settings"
    const val RESTORE_HINT = "Restore factory theme, colours, background, lyrics, playback and shortcuts; keep servers, library, favourites, playlists and radio"
    const val RESTORE_BUTTON = "Restore defaults"
    const val RESTORE_DIALOG_TITLE = "Restore default settings?"
    const val RESTORE_DIALOG_BODY = "Theme, colours, background, lyrics, playback and shortcuts will return to factory defaults. Servers, library, favourites, playlists and radio are kept; playback history, queue and cache settings are cleared. This cannot be undone."
    const val RESTORE_CONFIRM = "Restore"
    const val CANCEL = "Cancel"

    const val PAGE_HOME = "Home"
    const val PAGE_SEARCH = "Search"
    const val PAGE_PLAYING = "Now playing"
    const val PAGE_TOGETHER = "Listen together"
    const val PAGE_LOCAL = "Local music"
    const val PAGE_REMOTE = "Music servers"
    const val PAGE_RADIOS = "Radio"
    const val PAGE_STARS = "Favorites"
    const val PAGE_LISTS = "My playlists"
    const val PAGE_PREFS = "Settings"
    const val PAGE_SONGS = "Songs"
    const val PAGE_ALBUMS = "Albums"
    const val PAGE_ARTISTS = "Artists"
    const val PAGE_QUEUE = "Queue"
    const val TAB_GENERAL = "General"
    const val TAB_SOURCES = "Sources"
    const val TAB_ENGINE = "Engine"
    const val TAB_PLAYBACK = "Playback"
    const val TAB_LYRICS = "Lyrics"
    const val TAB_APPEARANCE = "Appearance"
    const val TAB_SHORTCUTS = "Shortcuts"
    const val TAB_ABOUT = "About & updates"
    const val ABOUT_VERSION = "Version"
    const val ABOUT_DEV_BUILD = "Development build"
    const val ABOUT_CHECK = "Check for updates"
    const val ABOUT_CHECKING = "Checking…"
    const val ABOUT_AUTO = "Check for updates automatically"
    const val ABOUT_AUTO_HINT = "Automatically check for the latest stable release"
    const val ABOUT_NOTES = "Release notes"
    const val ABOUT_CHECKING_UPDATES = "Checking for updates…"
    const val ABOUT_NO_RELEASE = "No stable release yet"
    const val ABOUT_UPDATE_UNAVAILABLE = "Online update is unavailable; download the installer from GitHub Releases instead. Existing settings and data are kept."
    const val ABOUT_DOWNLOAD_GITHUB = "Download installer from GitHub"
    const val ABOUT_NOT_CHECKED = "Not checked yet"
    const val ABOUT_NO_NOTES = "No release notes for this version"
    const val ABOUT_INSTALL = "Download and install"
    const val ABOUT_VIEW_NOTES = "View release notes"
    const val ABOUT_OPEN_NOTES_FAILED = "Could not open release notes"
    const val ABOUT_PROJECT_HOMEPAGE = "Project homepage"
}

internal val uiTextKeys: List<String> = listOf(
    UiText.INTERFACE, UiText.LANGUAGE, UiText.LANGUAGE_HINT, UiText.NICKNAME,
    UiText.NICKNAME_HINT, UiText.NOT_SET, UiText.SAVE_NICKNAME, UiText.LAYOUT,
    UiText.TITLE_ALIGNMENT, UiText.SIDEBAR_AND_HOME, UiText.SIDEBAR_AND_HOME_HINT,
    UiText.COLLAPSE, UiText.CUSTOMISE, UiText.SIDEBAR, UiText.HOME_SECTIONS,
    UiText.DEFAULTS, UiText.RESTORE_TITLE,
    UiText.RESTORE_HINT, UiText.RESTORE_BUTTON, UiText.RESTORE_DIALOG_TITLE,
    UiText.RESTORE_DIALOG_BODY, UiText.RESTORE_CONFIRM, UiText.CANCEL,
)

private val extraStrings: Map<Language, Map<String, String>> = mapOf(
    Language.TRADITIONAL_TW to mapOf(
        "Server address is required" to "伺服器位址不能為空",
        "Enter a Plex token" to "請輸入 Plex Token",
        "Enter a Jellyfin password or API key" to "請輸入 Jellyfin 密碼或 API Key",
        "Username is required" to "使用者名稱不能為空",
    ),
    Language.TRADITIONAL_HK to mapOf(
        "Server address is required" to "伺服器地址不能為空",
        "Enter a Plex token" to "請輸入 Plex Token",
        "Enter a Jellyfin password or API key" to "請輸入 Jellyfin 密碼或 API Key",
        "Username is required" to "使用者名稱不能為空",
    ),
    Language.GERMAN to mapOf(
        "Server address is required" to "Serveradresse ist erforderlich",
        "Enter a Plex token" to "Plex-Token eingeben",
        "Enter a Jellyfin password or API key" to "Jellyfin-Passwort oder API-Schlüssel eingeben",
        "Username is required" to "Benutzername ist erforderlich",
    ),
    Language.FRENCH to mapOf(
        "Server address is required" to "L'adresse du serveur est requise",
        "Enter a Plex token" to "Saisissez un jeton Plex",
        "Enter a Jellyfin password or API key" to "Saisissez un mot de passe ou une clé API Jellyfin",
        "Username is required" to "Le nom d'utilisateur est requis",
    ),
    Language.RUSSIAN to mapOf(
        "Server address is required" to "Укажите адрес сервера",
        "Enter a Plex token" to "Введите токен Plex",
        "Enter a Jellyfin password or API key" to "Введите пароль Jellyfin или ключ API",
        "Username is required" to "Укажите имя пользователя",
    ),
    Language.SPANISH to mapOf(
        "Server address is required" to "La dirección del servidor es obligatoria",
        "Enter a Plex token" to "Introduce un token de Plex",
        "Enter a Jellyfin password or API key" to "Introduce la contraseña o clave API de Jellyfin",
        "Username is required" to "El nombre de usuario es obligatorio",
    ),
    Language.PORTUGUESE_PT to mapOf(
        "Server address is required" to "O endereço do servidor é obrigatório",
        "Enter a Plex token" to "Introduza um token Plex",
        "Enter a Jellyfin password or API key" to "Introduza a palavra-passe ou chave API do Jellyfin",
        "Username is required" to "O nome de utilizador é obrigatório",
    ),
    Language.PORTUGUESE_BR to mapOf(
        "Server address is required" to "O endereço do servidor é obrigatório",
        "Enter a Plex token" to "Insira um token do Plex",
        "Enter a Jellyfin password or API key" to "Insira a senha ou chave de API do Jellyfin",
        "Username is required" to "O nome de usuário é obrigatório",
    ),
    Language.JAPANESE to mapOf(
        "Server address is required" to "サーバーアドレスは必須です",
        "Enter a Plex token" to "Plexトークンを入力してください",
        "Enter a Jellyfin password or API key" to "JellyfinのパスワードまたはAPIキーを入力してください",
        "Username is required" to "ユーザー名は必須です",
    ),
    Language.KOREAN to mapOf(
        "Server address is required" to "서버 주소가 필요합니다",
        "Enter a Plex token" to "Plex 토큰을 입력하세요",
        "Enter a Jellyfin password or API key" to "Jellyfin 비밀번호 또는 API 키를 입력하세요",
        "Username is required" to "사용자 이름이 필요합니다",
    ),
    Language.DUTCH to mapOf(
        "Server address is required" to "Serveradres is vereist",
        "Enter a Plex token" to "Voer een Plex-token in",
        "Enter a Jellyfin password or API key" to "Voer een Jellyfin-wachtwoord of API-sleutel in",
        "Username is required" to "Gebruikersnaam is vereist",
    ),
    Language.ITALIAN to mapOf(
        "Server address is required" to "L'indirizzo del server è obbligatorio",
        "Enter a Plex token" to "Inserisci un token Plex",
        "Enter a Jellyfin password or API key" to "Inserisci la password o la chiave API di Jellyfin",
        "Username is required" to "Il nome utente è obbligatorio",
    ),
    Language.POLISH to mapOf(
        "Server address is required" to "Adres serwera jest wymagany",
        "Enter a Plex token" to "Wprowadź token Plex",
        "Enter a Jellyfin password or API key" to "Wprowadź hasło lub klucz API Jellyfin",
        "Username is required" to "Nazwa użytkownika jest wymagana",
    ),
    Language.UKRAINIAN to mapOf(
        "Server address is required" to "Вкажіть адресу сервера",
        "Enter a Plex token" to "Введіть токен Plex",
        "Enter a Jellyfin password or API key" to "Введіть пароль Jellyfin або ключ API",
        "Username is required" to "Вкажіть ім'я користувача",
    ),
    Language.CZECH to mapOf(
        "Server address is required" to "Adresa serveru je povinná",
        "Enter a Plex token" to "Zadejte token Plex",
        "Enter a Jellyfin password or API key" to "Zadejte heslo nebo klíč API Jellyfin",
        "Username is required" to "Uživatelské jméno je povinné",
    ),
    Language.SWEDISH to mapOf(
        "Server address is required" to "Serveradressen krävs",
        "Enter a Plex token" to "Ange en Plex-token",
        "Enter a Jellyfin password or API key" to "Ange Jellyfin-lösenord eller API-nyckel",
        "Username is required" to "Användarnamn krävs",
    ),
    Language.HUNGARIAN to mapOf(
        "Server address is required" to "A kiszolgáló címe kötelező",
        "Enter a Plex token" to "Adjon meg egy Plex-tokent",
        "Enter a Jellyfin password or API key" to "Adja meg a Jellyfin jelszavát vagy API-kulcsát",
        "Username is required" to "A felhasználónév kötelező",
    ),
)

private val allStringTables by lazy {
    listOf(
        strings, extraStrings, navigationStrings, settingsStrings, playbackStrings,
        playbackCacheStrings, playbackCacheHintStrings, playbackCacheUiStrings,
        playerLyricStrings, lyricMoreStrings, lyricHintStrings, lyricSourceStrings,
        lyricSourceMoreStrings, lyricSourceDialogStrings, shortcutSettingsStrings,
        shortcutActionStrings, shortcutDialogStrings, appearanceStrings,
        interactionColorStrings, appearanceBackgroundStrings, appearanceBackgroundHintStrings,
        backgroundExtraStrings, appearanceOptionStrings, wave3SecurityStrings,
    )
}

private val mergedStrings: Map<Language, Map<String, String>> by lazy {
    Language.entries.associateWith { language ->
        allStringTables.fold(emptyMap()) { acc, table ->
            val values = table[language]
            when {
                values.isNullOrEmpty() -> acc
                acc.isEmpty() -> values
                else -> acc + values
            }
        }
    }
}

private object LocaleJson {
    fun load(code: String): Map<String, String> = runCatching {
        val stream = LocaleJson::class.java.getResourceAsStream("/i18n/$code.json")
            ?: return@runCatching emptyMap()
        val text = stream.bufferedReader(Charsets.UTF_8).use { it.readText() }
        Json.decodeFromString<Map<String, String>>(text)
    }.getOrDefault(emptyMap())
}

/** Machine-translated baseline shipped as JSON so other clients can reuse the same files.
 *  Hand-curated Kotlin tables are consulted first and always win. */
private val machineStrings: Map<Language, Map<String, String>> by lazy {
    Language.entries.associateWith { language ->
        LocaleJson.load(language.code)
    }
}

internal fun machineStringsFor(language: Language): Map<String, String> =
    machineStrings[language].orEmpty()

/** English is the canonical key; locale table first, then English, then Chinese fallback. */
internal fun lookupString(key: String): String? =
    mergedStrings[L.language]?.get(key)
        ?: extraStrings[L.language]?.get(key)
        ?: machineStrings[L.language]?.get(key)
        ?: mergedStrings[Language.ENGLISH]?.get(key)
        ?: mergedStrings[Language.CHINESE]?.get(key)

/**
 * Full key -> localized string map for another UI process (the WinUI client). English keys are
 * always present; the selected locale and machine translations override them.
 */
internal fun exportStrings(language: Language): Map<String, String> = buildMap {
    putAll(mergedStrings[Language.ENGLISH].orEmpty())
    putAll(extraStrings[language].orEmpty())
    putAll(machineStrings[language].orEmpty())
    putAll(mergedStrings[language].orEmpty())
}

internal fun hasTranslation(language: Language, key: String): Boolean =
    mergedStrings[language]?.containsKey(key) == true ||
        extraStrings[language]?.containsKey(key) == true ||
        machineStrings[language]?.containsKey(key) == true

/** Resource tables share English keys, so the same key must never carry two translations in
 *  one locale. This guards navigation labels against colliding with shortcut/appearance keys. */
internal fun conflictingTranslationKeys(): List<String> {
    val values = mutableMapOf<Pair<Language, String>, MutableSet<String>>()
    for (table in allStringTables) {
        for ((language, entries) in table) {
            for ((key, value) in entries) {
                values.getOrPut(language to key) { mutableSetOf() }.add(value)
            }
        }
    }
    return values.filterValues { it.size > 1 }.keys
        .map { (language, key) -> "${language.code}:$key" }
        .sorted()
}

internal fun t(key: String): String = lookupString(key) ?: key

/** Template lookup for counts, progress and names. `%d`/`%s` are filled in order. */
internal fun tf(zh: String, en: String, vararg args: Any?): String {
    val text = lookupString(en) ?: if (L.chinese) zh else en
    var index = 0
    return Regex("%[ds]").replace(text) {
        args.getOrNull(index++)?.toString() ?: it.value
    }
}
private val strings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to mapOf(
        UiText.INTERFACE to "界面",
        UiText.LANGUAGE to "语言",
        UiText.LANGUAGE_HINT to "界面语言立即生效",
        UiText.NICKNAME to "昵称",
        UiText.NICKNAME_HINT to "显示在首页欢迎语中",
        UiText.NOT_SET to "未设置",
        UiText.SAVE_NICKNAME to "保存昵称",
        UiText.LAYOUT to "布局",
        UiText.TITLE_ALIGNMENT to "播放页标题对齐",
        UiText.SIDEBAR_AND_HOME to "导航栏与首页栏目",
        UiText.SIDEBAR_AND_HOME_HINT to "选择侧边栏显示的页面和首页显示的分区",
        UiText.COLLAPSE to "收起",
        UiText.CUSTOMISE to "自定义",
        UiText.SIDEBAR to "导航栏",
        UiText.HOME_SECTIONS to "首页栏目",
        UiText.DEFAULTS to "默认配置",
        UiText.RESTORE_TITLE to "恢复默认设置",
        UiText.RESTORE_HINT to "恢复主题、颜色、背景、歌词、播放和快捷键的出厂默认；保留服务器账号、音乐库、收藏、歌单和电台",
        UiText.RESTORE_BUTTON to "恢复默认设置",
        UiText.RESTORE_DIALOG_TITLE to "恢复默认设置？",
        UiText.RESTORE_DIALOG_BODY to "主题、颜色、背景、歌词、播放和快捷键将恢复出厂默认。服务器账号、音乐库、收藏、歌单和电台会保留；播放记录、播放队列和缓存设置会清除。此操作不可撤销。",
        UiText.RESTORE_CONFIRM to "确认恢复",
        UiText.CANCEL to "取消",
    ),
    Language.TRADITIONAL_TW to mapOf(
        UiText.INTERFACE to "介面",
        UiText.LANGUAGE to "語言",
        UiText.LANGUAGE_HINT to "介面語言立即生效",
        UiText.NICKNAME to "暱稱",
        UiText.NICKNAME_HINT to "顯示在首頁歡迎訊息中",
        UiText.NOT_SET to "未設定",
        UiText.SAVE_NICKNAME to "儲存暱稱",
        UiText.LAYOUT to "版面配置",
        UiText.TITLE_ALIGNMENT to "播放頁標題對齊",
        UiText.SIDEBAR_AND_HOME to "導覽列與首頁區塊",
        UiText.SIDEBAR_AND_HOME_HINT to "選擇側邊欄顯示的頁面與首頁顯示的區塊",
        UiText.COLLAPSE to "收合",
        UiText.CUSTOMISE to "自訂",
        UiText.SIDEBAR to "導覽列",
        UiText.HOME_SECTIONS to "首頁區塊",
        UiText.DEFAULTS to "預設設定",
        UiText.RESTORE_TITLE to "還原預設設定",
        UiText.RESTORE_HINT to "還原主題、色彩、背景、歌詞、播放與快速鍵的出廠預設；保留伺服器帳號、音樂庫、收藏、歌單與電台",
        UiText.RESTORE_BUTTON to "還原預設設定",
        UiText.RESTORE_DIALOG_TITLE to "還原預設設定？",
        UiText.RESTORE_DIALOG_BODY to "主題、色彩、背景、歌詞、播放與快速鍵將還原為出廠預設。伺服器帳號、音樂庫、收藏、歌單與電台會保留；播放紀錄、播放佇列與快取設定會清除。此操作無法復原。",
        UiText.RESTORE_CONFIRM to "確認還原",
        UiText.CANCEL to "取消",
    ),
    Language.TRADITIONAL_HK to mapOf(
        UiText.INTERFACE to "介面",
        UiText.LANGUAGE to "語言",
        UiText.LANGUAGE_HINT to "介面語言即時生效",
        UiText.NICKNAME to "暱稱",
        UiText.NICKNAME_HINT to "顯示於首頁歡迎語句",
        UiText.NOT_SET to "未設定",
        UiText.SAVE_NICKNAME to "儲存暱稱",
        UiText.LAYOUT to "版面配置",
        UiText.TITLE_ALIGNMENT to "播放頁標題對齊",
        UiText.SIDEBAR_AND_HOME to "導覽列與首頁欄目",
        UiText.SIDEBAR_AND_HOME_HINT to "選擇側邊欄顯示的頁面及首頁顯示的欄目",
        UiText.COLLAPSE to "收起",
        UiText.CUSTOMISE to "自訂",
        UiText.SIDEBAR to "導覽列",
        UiText.HOME_SECTIONS to "首頁欄目",
        UiText.DEFAULTS to "預設設定",
        UiText.RESTORE_TITLE to "還原預設設定",
        UiText.RESTORE_HINT to "還原主題、顏色、背景、歌詞、播放及快捷鍵的出廠預設；保留伺服器帳戶、音樂庫、收藏、歌單及電台",
        UiText.RESTORE_BUTTON to "還原預設設定",
        UiText.RESTORE_DIALOG_TITLE to "還原預設設定？",
        UiText.RESTORE_DIALOG_BODY to "主題、顏色、背景、歌詞、播放及快捷鍵將還原至出廠預設。伺服器帳戶、音樂庫、收藏、歌單及電台會保留；播放記錄、播放佇列及快取設定會清除。此操作無法復原。",
        UiText.RESTORE_CONFIRM to "確認還原",
        UiText.CANCEL to "取消",
    ),
    Language.ENGLISH to mapOf(
        UiText.INTERFACE to "Interface",
        UiText.LANGUAGE to "Language",
        UiText.LANGUAGE_HINT to "Changes apply immediately",
        UiText.NICKNAME to "Nickname",
        UiText.NICKNAME_HINT to "Shown in the home greeting",
        UiText.NOT_SET to "Not set",
        UiText.SAVE_NICKNAME to "Save nickname",
        UiText.LAYOUT to "Layout",
        UiText.TITLE_ALIGNMENT to "Title alignment",
        UiText.SIDEBAR_AND_HOME to "Sidebar and home sections",
        UiText.SIDEBAR_AND_HOME_HINT to "Choose which pages and home sections are visible",
        UiText.COLLAPSE to "Collapse",
        UiText.CUSTOMISE to "Customise",
        UiText.SIDEBAR to "Sidebar",
        UiText.HOME_SECTIONS to "Home sections",
        UiText.DEFAULTS to "Defaults",
        UiText.RESTORE_TITLE to "Restore default settings",
        UiText.RESTORE_HINT to "Restore factory theme, colours, background, lyrics, playback and shortcuts; keep servers, library, favourites, playlists and radio",
        UiText.RESTORE_BUTTON to "Restore defaults",
        UiText.RESTORE_DIALOG_TITLE to "Restore default settings?",
        UiText.RESTORE_DIALOG_BODY to "Theme, colours, background, lyrics, playback and shortcuts will return to factory defaults. Servers, library, favourites, playlists and radio are kept; playback history, queue and cache settings are cleared. This cannot be undone.",
        UiText.RESTORE_CONFIRM to "Restore",
        UiText.CANCEL to "Cancel",
    ),
    Language.GERMAN to mapOf(
        UiText.INTERFACE to "Oberfläche",
        UiText.LANGUAGE to "Sprache",
        UiText.LANGUAGE_HINT to "Änderungen werden sofort übernommen",
        UiText.NICKNAME to "Spitzname",
        UiText.NICKNAME_HINT to "Wird in der Begrüßung auf der Startseite angezeigt",
        UiText.NOT_SET to "Nicht festgelegt",
        UiText.SAVE_NICKNAME to "Spitzname speichern",
        UiText.LAYOUT to "Layout",
        UiText.TITLE_ALIGNMENT to "Titelausrichtung",
        UiText.SIDEBAR_AND_HOME to "Seitenleiste und Startseitenbereiche",
        UiText.SIDEBAR_AND_HOME_HINT to "Wähle, welche Seiten und Startseitenbereiche sichtbar sind",
        UiText.COLLAPSE to "Einklappen",
        UiText.CUSTOMISE to "Anpassen",
        UiText.SIDEBAR to "Seitenleiste",
        UiText.HOME_SECTIONS to "Startseitenbereiche",
        UiText.DEFAULTS to "Standardwerte",
        UiText.RESTORE_TITLE to "Standardeinstellungen wiederherstellen",
        UiText.RESTORE_HINT to "Theme, Farben, Hintergrund, Liedtexte, Wiedergabe und Tastenkürzel auf Werkseinstellungen zurücksetzen; Server, Bibliothek, Favoriten, Playlists und Radio bleiben erhalten",
        UiText.RESTORE_BUTTON to "Standard wiederherstellen",
        UiText.RESTORE_DIALOG_TITLE to "Standardeinstellungen wiederherstellen?",
        UiText.RESTORE_DIALOG_BODY to "Theme, Farben, Hintergrund, Liedtexte, Wiedergabe und Tastenkürzel werden auf Werkseinstellungen zurückgesetzt. Server, Bibliothek, Favoriten, Playlists und Radio bleiben erhalten; Wiedergabeverlauf, Warteschlange und Cache-Einstellungen werden gelöscht. Dies kann nicht rückgängig gemacht werden.",
        UiText.RESTORE_CONFIRM to "Wiederherstellen",
        UiText.CANCEL to "Abbrechen",
    ),
    Language.FRENCH to mapOf(
        UiText.INTERFACE to "Interface",
        UiText.LANGUAGE to "Langue",
        UiText.LANGUAGE_HINT to "Les changements s’appliquent immédiatement",
        UiText.NICKNAME to "Pseudo",
        UiText.NICKNAME_HINT to "Affiché dans le message d’accueil",
        UiText.NOT_SET to "Non défini",
        UiText.SAVE_NICKNAME to "Enregistrer le pseudo",
        UiText.LAYOUT to "Disposition",
        UiText.TITLE_ALIGNMENT to "Alignement du titre",
        UiText.SIDEBAR_AND_HOME to "Barre latérale et sections d’accueil",
        UiText.SIDEBAR_AND_HOME_HINT to "Choisissez les pages et sections d’accueil visibles",
        UiText.COLLAPSE to "Réduire",
        UiText.CUSTOMISE to "Personnaliser",
        UiText.SIDEBAR to "Barre latérale",
        UiText.HOME_SECTIONS to "Sections d’accueil",
        UiText.DEFAULTS to "Valeurs par défaut",
        UiText.RESTORE_TITLE to "Restaurer les paramètres par défaut",
        UiText.RESTORE_HINT to "Restaurer le thème, les couleurs, l’arrière-plan, les paroles, la lecture et les raccourcis d’usine ; conserver les serveurs, la bibliothèque, les favoris, les playlists et la radio",
        UiText.RESTORE_BUTTON to "Restaurer les valeurs par défaut",
        UiText.RESTORE_DIALOG_TITLE to "Restaurer les paramètres par défaut ?",
        UiText.RESTORE_DIALOG_BODY to "Le thème, les couleurs, l’arrière-plan, les paroles, la lecture et les raccourcis seront restaurés aux valeurs d’usine. Les serveurs, la bibliothèque, les favoris, les playlists et la radio sont conservés ; l’historique, la file d’attente et les réglages de cache seront effacés. Cette action est irréversible.",
        UiText.RESTORE_CONFIRM to "Restaurer",
        UiText.CANCEL to "Annuler",
    ),
    Language.RUSSIAN to mapOf(
        UiText.INTERFACE to "Интерфейс",
        UiText.LANGUAGE to "Язык",
        UiText.LANGUAGE_HINT to "Изменения применяются сразу",
        UiText.NICKNAME to "Псевдоним",
        UiText.NICKNAME_HINT to "Отображается в приветствии на главной странице",
        UiText.NOT_SET to "Не задан",
        UiText.SAVE_NICKNAME to "Сохранить псевдоним",
        UiText.LAYOUT to "Макет",
        UiText.TITLE_ALIGNMENT to "Выравнивание заголовка",
        UiText.SIDEBAR_AND_HOME to "Боковая панель и разделы главной",
        UiText.SIDEBAR_AND_HOME_HINT to "Выберите видимые страницы и разделы главной",
        UiText.COLLAPSE to "Свернуть",
        UiText.CUSTOMISE to "Настроить",
        UiText.SIDEBAR to "Боковая панель",
        UiText.HOME_SECTIONS to "Разделы главной",
        UiText.DEFAULTS to "Значения по умолчанию",
        UiText.RESTORE_TITLE to "Восстановить настройки по умолчанию",
        UiText.RESTORE_HINT to "Восстановить заводские тему, цвета, фон, тексты песен, воспроизведение и горячие клавиши; серверы, библиотека, избранное, плейлисты и радио сохраняются",
        UiText.RESTORE_BUTTON to "Восстановить по умолчанию",
        UiText.RESTORE_DIALOG_TITLE to "Восстановить настройки по умолчанию?",
        UiText.RESTORE_DIALOG_BODY to "Тема, цвета, фон, тексты песен, воспроизведение и горячие клавиши будут сброшены к заводским. Серверы, библиотека, избранное, плейлисты и радио сохранятся; история, очередь и настройки кэша будут очищены. Это действие необратимо.",
        UiText.RESTORE_CONFIRM to "Восстановить",
        UiText.CANCEL to "Отмена",
    ),
    Language.SPANISH to mapOf(
        UiText.INTERFACE to "Interfaz",
        UiText.LANGUAGE to "Idioma",
        UiText.LANGUAGE_HINT to "Los cambios se aplican al instante",
        UiText.NICKNAME to "Apodo",
        UiText.NICKNAME_HINT to "Se muestra en el saludo de inicio",
        UiText.NOT_SET to "Sin definir",
        UiText.SAVE_NICKNAME to "Guardar apodo",
        UiText.LAYOUT to "Diseño",
        UiText.TITLE_ALIGNMENT to "Alineación del título",
        UiText.SIDEBAR_AND_HOME to "Barra lateral y secciones de inicio",
        UiText.SIDEBAR_AND_HOME_HINT to "Elige qué páginas y secciones de inicio se ven",
        UiText.COLLAPSE to "Contraer",
        UiText.CUSTOMISE to "Personalizar",
        UiText.SIDEBAR to "Barra lateral",
        UiText.HOME_SECTIONS to "Secciones de inicio",
        UiText.DEFAULTS to "Valores predeterminados",
        UiText.RESTORE_TITLE to "Restaurar configuración predeterminada",
        UiText.RESTORE_HINT to "Restaurar el tema, colores, fondo, letras, reproducción y atajos de fábrica; se conservan servidores, biblioteca, favoritos, listas y radio",
        UiText.RESTORE_BUTTON to "Restaurar valores",
        UiText.RESTORE_DIALOG_TITLE to "¿Restaurar configuración predeterminada?",
        UiText.RESTORE_DIALOG_BODY to "El tema, los colores, el fondo, las letras, la reproducción y los atajos volverán a los valores de fábrica. Se conservan servidores, biblioteca, favoritos, listas y radio; se borrarán el historial, la cola y la configuración de caché. Esta acción no se puede deshacer.",
        UiText.RESTORE_CONFIRM to "Restaurar",
        UiText.CANCEL to "Cancelar",
    ),
    Language.PORTUGUESE_PT to mapOf(
        UiText.INTERFACE to "Interface",
        UiText.LANGUAGE to "Idioma",
        UiText.LANGUAGE_HINT to "As alterações aplicam-se de imediato",
        UiText.NICKNAME to "Alcunha",
        UiText.NICKNAME_HINT to "Aparece na saudação do início",
        UiText.NOT_SET to "Não definida",
        UiText.SAVE_NICKNAME to "Guardar alcunha",
        UiText.LAYOUT to "Disposição",
        UiText.TITLE_ALIGNMENT to "Alinhamento do título",
        UiText.SIDEBAR_AND_HOME to "Barra lateral e secções do início",
        UiText.SIDEBAR_AND_HOME_HINT to "Escolha as páginas e secções do início visíveis",
        UiText.COLLAPSE to "Recolher",
        UiText.CUSTOMISE to "Personalizar",
        UiText.SIDEBAR to "Barra lateral",
        UiText.HOME_SECTIONS to "Secções do início",
        UiText.DEFAULTS to "Predefinições",
        UiText.RESTORE_TITLE to "Restaurar predefinições",
        UiText.RESTORE_HINT to "Restaurar o tema, as cores, o fundo, as letras, a reprodução e os atalhos de fábrica; manter servidores, biblioteca, favoritos, listas e rádio",
        UiText.RESTORE_BUTTON to "Restaurar predefinições",
        UiText.RESTORE_DIALOG_TITLE to "Restaurar predefinições?",
        UiText.RESTORE_DIALOG_BODY to "O tema, as cores, o fundo, as letras, a reprodução e os atalhos voltarão às predefinições de fábrica. Os servidores, a biblioteca, os favoritos, as listas e a rádio são mantidos; o histórico, a fila e as definições de cache serão apagados. Esta ação é irreversível.",
        UiText.RESTORE_CONFIRM to "Restaurar",
        UiText.CANCEL to "Cancelar",
    ),
    Language.PORTUGUESE_BR to mapOf(
        UiText.INTERFACE to "Interface",
        UiText.LANGUAGE to "Idioma",
        UiText.LANGUAGE_HINT to "As alterações são aplicadas imediatamente",
        UiText.NICKNAME to "Apelido",
        UiText.NICKNAME_HINT to "Exibido na saudação da página inicial",
        UiText.NOT_SET to "Não definido",
        UiText.SAVE_NICKNAME to "Salvar apelido",
        UiText.LAYOUT to "Layout",
        UiText.TITLE_ALIGNMENT to "Alinhamento do título",
        UiText.SIDEBAR_AND_HOME to "Barra lateral e seções da página inicial",
        UiText.SIDEBAR_AND_HOME_HINT to "Escolha quais páginas e seções da página inicial ficam visíveis",
        UiText.COLLAPSE to "Recolher",
        UiText.CUSTOMISE to "Personalizar",
        UiText.SIDEBAR to "Barra lateral",
        UiText.HOME_SECTIONS to "Seções da página inicial",
        UiText.DEFAULTS to "Padrões",
        UiText.RESTORE_TITLE to "Restaurar configurações padrão",
        UiText.RESTORE_HINT to "Restaurar tema, cores, plano de fundo, letras, reprodução e atalhos de fábrica; manter servidores, biblioteca, favoritos, playlists e rádio",
        UiText.RESTORE_BUTTON to "Restaurar padrões",
        UiText.RESTORE_DIALOG_TITLE to "Restaurar configurações padrão?",
        UiText.RESTORE_DIALOG_BODY to "O tema, as cores, o plano de fundo, as letras, a reprodução e os atalhos voltarão aos padrões de fábrica. Servidores, biblioteca, favoritos, playlists e rádio são mantidos; histórico, fila e configurações de cache serão apagados. Esta ação não pode ser desfeita.",
        UiText.RESTORE_CONFIRM to "Restaurar",
        UiText.CANCEL to "Cancelar",
    ),
    Language.JAPANESE to mapOf(
        UiText.INTERFACE to "インターフェース",
        UiText.LANGUAGE to "言語",
        UiText.LANGUAGE_HINT to "変更はすぐに反映されます",
        UiText.NICKNAME to "ニックネーム",
        UiText.NICKNAME_HINT to "ホームのあいさつに表示されます",
        UiText.NOT_SET to "未設定",
        UiText.SAVE_NICKNAME to "ニックネームを保存",
        UiText.LAYOUT to "レイアウト",
        UiText.TITLE_ALIGNMENT to "タイトルの配置",
        UiText.SIDEBAR_AND_HOME to "サイドバーとホームのセクション",
        UiText.SIDEBAR_AND_HOME_HINT to "表示するページとホームのセクションを選択",
        UiText.COLLAPSE to "折りたたむ",
        UiText.CUSTOMISE to "カスタマイズ",
        UiText.SIDEBAR to "サイドバー",
        UiText.HOME_SECTIONS to "ホームのセクション",
        UiText.DEFAULTS to "デフォルト",
        UiText.RESTORE_TITLE to "デフォルト設定を復元",
        UiText.RESTORE_HINT to "テーマ、色、背景、歌詞、再生、ショートカットを工場出荷時の設定に戻します。サーバー、ライブラリ、お気に入り、プレイリスト、ラジオは保持されます",
        UiText.RESTORE_BUTTON to "デフォルトに戻す",
        UiText.RESTORE_DIALOG_TITLE to "デフォルト設定を復元しますか？",
        UiText.RESTORE_DIALOG_BODY to "テーマ、色、背景、歌詞、再生、ショートカットが工場出荷時の設定に戻ります。サーバー、ライブラリ、お気に入り、プレイリスト、ラジオは保持され、再生履歴、キュー、キャッシュ設定は削除されます。この操作は元に戻せません。",
        UiText.RESTORE_CONFIRM to "復元",
        UiText.CANCEL to "キャンセル",
    ),
    Language.KOREAN to mapOf(
        UiText.INTERFACE to "인터페이스",
        UiText.LANGUAGE to "언어",
        UiText.LANGUAGE_HINT to "변경 사항이 즉시 적용됩니다",
        UiText.NICKNAME to "닉네임",
        UiText.NICKNAME_HINT to "홈 인사말에 표시됩니다",
        UiText.NOT_SET to "설정 안 함",
        UiText.SAVE_NICKNAME to "닉네임 저장",
        UiText.LAYOUT to "레이아웃",
        UiText.TITLE_ALIGNMENT to "제목 정렬",
        UiText.SIDEBAR_AND_HOME to "사이드바 및 홈 섹션",
        UiText.SIDEBAR_AND_HOME_HINT to "표시할 페이지와 홈 섹션을 선택하세요",
        UiText.COLLAPSE to "접기",
        UiText.CUSTOMISE to "사용자 지정",
        UiText.SIDEBAR to "사이드바",
        UiText.HOME_SECTIONS to "홈 섹션",
        UiText.DEFAULTS to "기본값",
        UiText.RESTORE_TITLE to "기본 설정 복원",
        UiText.RESTORE_HINT to "테마, 색상, 배경, 가사, 재생 및 단축키를 공장 기본값으로 복원합니다. 서버, 라이브러리, 즐겨찾기, 재생목록 및 라디오는 유지됩니다",
        UiText.RESTORE_BUTTON to "기본값 복원",
        UiText.RESTORE_DIALOG_TITLE to "기본 설정을 복원할까요?",
        UiText.RESTORE_DIALOG_BODY to "테마, 색상, 배경, 가사, 재생 및 단축키가 공장 기본값으로 돌아갑니다. 서버, 라이브러리, 즐겨찾기, 재생목록 및 라디오는 유지되며 재생 기록, 대기열 및 캐시 설정은 삭제됩니다. 이 작업은 되돌릴 수 없습니다.",
        UiText.RESTORE_CONFIRM to "복원",
        UiText.CANCEL to "취소",
    ),
    Language.DUTCH to mapOf(
        UiText.INTERFACE to "Interface",
        UiText.LANGUAGE to "Taal",
        UiText.LANGUAGE_HINT to "Wijzigingen worden direct toegepast",
        UiText.NICKNAME to "Bijnaam",
        UiText.NICKNAME_HINT to "Wordt getoond in de begroeting op de startpagina",
        UiText.NOT_SET to "Niet ingesteld",
        UiText.SAVE_NICKNAME to "Bijnaam opslaan",
        UiText.LAYOUT to "Indeling",
        UiText.TITLE_ALIGNMENT to "Titeluitlijning",
        UiText.SIDEBAR_AND_HOME to "Zijbalk en startpagina-secties",
        UiText.SIDEBAR_AND_HOME_HINT to "Kies welke pagina's en startpagina-secties zichtbaar zijn",
        UiText.COLLAPSE to "Inklappen",
        UiText.CUSTOMISE to "Aanpassen",
        UiText.SIDEBAR to "Zijbalk",
        UiText.HOME_SECTIONS to "Startpagina-secties",
        UiText.DEFAULTS to "Standaardwaarden",
        UiText.RESTORE_TITLE to "Standaardinstellingen herstellen",
        UiText.RESTORE_HINT to "Thema, kleuren, achtergrond, songteksten, afspelen en sneltoetsen terugzetten naar fabrieksinstellingen; servers, bibliotheek, favorieten, afspeellijsten en radio blijven behouden",
        UiText.RESTORE_BUTTON to "Standaardwaarden herstellen",
        UiText.RESTORE_DIALOG_TITLE to "Standaardinstellingen herstellen?",
        UiText.RESTORE_DIALOG_BODY to "Thema, kleuren, achtergrond, songteksten, afspelen en sneltoetsen worden teruggezet naar fabrieksinstellingen. Servers, bibliotheek, favorieten, afspeellijsten en radio blijven behouden; afspeelgeschiedenis, wachtrij en cache-instellingen worden gewist. Dit kan niet ongedaan worden gemaakt.",
        UiText.RESTORE_CONFIRM to "Herstellen",
        UiText.CANCEL to "Annuleren",
    ),
    Language.ITALIAN to mapOf(
        UiText.INTERFACE to "Interfaccia",
        UiText.LANGUAGE to "Lingua",
        UiText.LANGUAGE_HINT to "Le modifiche vengono applicate subito",
        UiText.NICKNAME to "Soprannome",
        UiText.NICKNAME_HINT to "Mostrato nel saluto della schermata iniziale",
        UiText.NOT_SET to "Non impostato",
        UiText.SAVE_NICKNAME to "Salva soprannome",
        UiText.LAYOUT to "Layout",
        UiText.TITLE_ALIGNMENT to "Allineamento del titolo",
        UiText.SIDEBAR_AND_HOME to "Barra laterale e sezioni iniziali",
        UiText.SIDEBAR_AND_HOME_HINT to "Scegli quali pagine e sezioni iniziali mostrare",
        UiText.COLLAPSE to "Comprimi",
        UiText.CUSTOMISE to "Personalizza",
        UiText.SIDEBAR to "Barra laterale",
        UiText.HOME_SECTIONS to "Sezioni iniziali",
        UiText.DEFAULTS to "Valori predefiniti",
        UiText.RESTORE_TITLE to "Ripristina impostazioni predefinite",
        UiText.RESTORE_HINT to "Ripristina tema, colori, sfondo, testi, riproduzione e scorciatoie ai valori di fabbrica; server, libreria, preferiti, playlist e radio vengono mantenuti",
        UiText.RESTORE_BUTTON to "Ripristina valori predefiniti",
        UiText.RESTORE_DIALOG_TITLE to "Ripristinare le impostazioni predefinite?",
        UiText.RESTORE_DIALOG_BODY to "Tema, colori, sfondo, testi, riproduzione e scorciatoie torneranno ai valori di fabbrica. Server, libreria, preferiti, playlist e radio vengono mantenuti; cronologia, coda e impostazioni della cache verranno cancellate. L'operazione non può essere annullata.",
        UiText.RESTORE_CONFIRM to "Ripristina",
        UiText.CANCEL to "Annulla",
    ),
    Language.POLISH to mapOf(
        UiText.INTERFACE to "Interfejs",
        UiText.LANGUAGE to "Język",
        UiText.LANGUAGE_HINT to "Zmiany są stosowane natychmiast",
        UiText.NICKNAME to "Pseudonim",
        UiText.NICKNAME_HINT to "Wyświetlany w powitaniu na stronie głównej",
        UiText.NOT_SET to "Nie ustawiono",
        UiText.SAVE_NICKNAME to "Zapisz pseudonim",
        UiText.LAYOUT to "Układ",
        UiText.TITLE_ALIGNMENT to "Wyrównanie tytułu",
        UiText.SIDEBAR_AND_HOME to "Pasek boczny i sekcje strony głównej",
        UiText.SIDEBAR_AND_HOME_HINT to "Wybierz widoczne strony i sekcje strony głównej",
        UiText.COLLAPSE to "Zwiń",
        UiText.CUSTOMISE to "Dostosuj",
        UiText.SIDEBAR to "Pasek boczny",
        UiText.HOME_SECTIONS to "Sekcje strony głównej",
        UiText.DEFAULTS to "Domyślne",
        UiText.RESTORE_TITLE to "Przywróć ustawienia domyślne",
        UiText.RESTORE_HINT to "Przywróć fabryczny motyw, kolory, tło, teksty, odtwarzanie i skróty; serwery, biblioteka, ulubione, playlisty i radio zostaną zachowane",
        UiText.RESTORE_BUTTON to "Przywróć domyślne",
        UiText.RESTORE_DIALOG_TITLE to "Przywrócić ustawienia domyślne?",
        UiText.RESTORE_DIALOG_BODY to "Motyw, kolory, tło, teksty, odtwarzanie i skróty zostaną przywrócone do ustawień fabrycznych. Serwery, biblioteka, ulubione, playlisty i radio zostaną zachowane; historia, kolejka i ustawienia pamięci podręcznej zostaną wyczyszczone. Tej operacji nie można cofnąć.",
        UiText.RESTORE_CONFIRM to "Przywróć",
        UiText.CANCEL to "Anuluj",
    ),
    Language.UKRAINIAN to mapOf(
        UiText.INTERFACE to "Інтерфейс",
        UiText.LANGUAGE to "Мова",
        UiText.LANGUAGE_HINT to "Зміни застосовуються негайно",
        UiText.NICKNAME to "Псевдонім",
        UiText.NICKNAME_HINT to "Показується у привітанні на головній сторінці",
        UiText.NOT_SET to "Не задано",
        UiText.SAVE_NICKNAME to "Зберегти псевдонім",
        UiText.LAYOUT to "Макет",
        UiText.TITLE_ALIGNMENT to "Вирівнювання заголовка",
        UiText.SIDEBAR_AND_HOME to "Бічна панель і розділи головної",
        UiText.SIDEBAR_AND_HOME_HINT to "Виберіть видимі сторінки та розділи головної",
        UiText.COLLAPSE to "Згорнути",
        UiText.CUSTOMISE to "Налаштувати",
        UiText.SIDEBAR to "Бічна панель",
        UiText.HOME_SECTIONS to "Розділи головної",
        UiText.DEFAULTS to "Значення за замовчуванням",
        UiText.RESTORE_TITLE to "Відновити налаштування за замовчуванням",
        UiText.RESTORE_HINT to "Відновити заводські тему, кольори, фон, тексти пісень, відтворення й гарячі клавіші; сервери, бібліотека, вибране, плейлисти й радіо зберігаються",
        UiText.RESTORE_BUTTON to "Відновити типові",
        UiText.RESTORE_DIALOG_TITLE to "Відновити налаштування за замовчуванням?",
        UiText.RESTORE_DIALOG_BODY to "Тему, кольори, фон, тексти пісень, відтворення й гарячі клавіші буде скинуто до заводських. Сервери, бібліотека, вибране, плейлисти й радіо збережуться; історію, чергу й налаштування кешу буде очищено. Цю дію неможливо скасувати.",
        UiText.RESTORE_CONFIRM to "Відновити",
        UiText.CANCEL to "Скасувати",
    ),
    Language.CZECH to mapOf(
        UiText.INTERFACE to "Rozhraní",
        UiText.LANGUAGE to "Jazyk",
        UiText.LANGUAGE_HINT to "Změny se projeví okamžitě",
        UiText.NICKNAME to "Přezdívka",
        UiText.NICKNAME_HINT to "Zobrazuje se v přivítání na domovské stránce",
        UiText.NOT_SET to "Nenastaveno",
        UiText.SAVE_NICKNAME to "Uložit přezdívku",
        UiText.LAYOUT to "Rozvržení",
        UiText.TITLE_ALIGNMENT to "Zarovnání názvu",
        UiText.SIDEBAR_AND_HOME to "Postranní panel a sekce domovské stránky",
        UiText.SIDEBAR_AND_HOME_HINT to "Vyberte viditelné stránky a sekce domovské stránky",
        UiText.COLLAPSE to "Sbalit",
        UiText.CUSTOMISE to "Přizpůsobit",
        UiText.SIDEBAR to "Postranní panel",
        UiText.HOME_SECTIONS to "Sekce domovské stránky",
        UiText.DEFAULTS to "Výchozí hodnoty",
        UiText.RESTORE_TITLE to "Obnovit výchozí nastavení",
        UiText.RESTORE_HINT to "Obnovit výchozí motiv, barvy, pozadí, texty, přehrávání a klávesové zkratky z výroby; servery, knihovna, oblíbené, seznamy skladeb a rádio zůstanou zachovány",
        UiText.RESTORE_BUTTON to "Obnovit výchozí",
        UiText.RESTORE_DIALOG_TITLE to "Obnovit výchozí nastavení?",
        UiText.RESTORE_DIALOG_BODY to "Motiv, barvy, pozadí, texty, přehrávání a klávesové zkratky se vrátí k továrnímu nastavení. Servery, knihovna, oblíbené, seznamy skladeb a rádio zůstanou zachovány; historie přehrávání, fronta a nastavení mezipaměti budou vymazány. Tuto akci nelze vrátit zpět.",
        UiText.RESTORE_CONFIRM to "Obnovit",
        UiText.CANCEL to "Zrušit",
    ),
    Language.HUNGARIAN to mapOf(
        UiText.INTERFACE to "Felület",
        UiText.LANGUAGE to "Nyelv",
        UiText.LANGUAGE_HINT to "A módosítások azonnal érvénybe lépnek",
        UiText.NICKNAME to "Becenév",
        UiText.NICKNAME_HINT to "A kezdőlap üdvözlőszövegében jelenik meg",
        UiText.NOT_SET to "Nincs megadva",
        UiText.SAVE_NICKNAME to "Becenév mentése",
        UiText.LAYOUT to "Elrendezés",
        UiText.TITLE_ALIGNMENT to "Cím igazítása",
        UiText.SIDEBAR_AND_HOME to "Oldalsáv és kezdőlap-szakaszok",
        UiText.SIDEBAR_AND_HOME_HINT to "Válaszd ki a látható oldalakat és kezdőlap-szakaszokat",
        UiText.COLLAPSE to "Összecsukás",
        UiText.CUSTOMISE to "Testreszabás",
        UiText.SIDEBAR to "Oldalsáv",
        UiText.HOME_SECTIONS to "Kezdőlap szakaszai",
        UiText.DEFAULTS to "Alapértelmezések",
        UiText.RESTORE_TITLE to "Alapértelmezett beállítások visszaállítása",
        UiText.RESTORE_HINT to "Téma, színek, háttér, dalszövegek, lejátszás és gyorsbillentyűk visszaállítása gyári értékre; a szerverek, könyvtár, kedvencek, lejátszási listák és rádió megmarad",
        UiText.RESTORE_BUTTON to "Alapértelmezések visszaállítása",
        UiText.RESTORE_DIALOG_TITLE to "Visszaállítod az alapértelmezett beállításokat?",
        UiText.RESTORE_DIALOG_BODY to "A téma, a színek, a háttér, a dalszövegek, a lejátszás és a gyorsbillentyűk visszaállnak gyári értékre. A szerverek, a könyvtár, a kedvencek, a lejátszási listák és a rádió megmaradnak; a lejátszási előzmények, a várólista és a gyorsítótár beállításai törlődnek. Ez a művelet nem vonható vissza.",
        UiText.RESTORE_CONFIRM to "Visszaállítás",
        UiText.CANCEL to "Mégse",
    ),
    Language.SWEDISH to mapOf(
        UiText.INTERFACE to "Gränssnitt",
        UiText.LANGUAGE to "Språk",
        UiText.LANGUAGE_HINT to "Ändringar tillämpas direkt",
        UiText.NICKNAME to "Smeknamn",
        UiText.NICKNAME_HINT to "Visas i hälsningen på startsidan",
        UiText.NOT_SET to "Inte angivet",
        UiText.SAVE_NICKNAME to "Spara smeknamn",
        UiText.LAYOUT to "Layout",
        UiText.TITLE_ALIGNMENT to "Rubrikjustering",
        UiText.SIDEBAR_AND_HOME to "Sidofält och startsidans avsnitt",
        UiText.SIDEBAR_AND_HOME_HINT to "Välj vilka sidor och avsnitt på startsidan som ska visas",
        UiText.COLLAPSE to "Fäll ihop",
        UiText.CUSTOMISE to "Anpassa",
        UiText.SIDEBAR to "Sidofält",
        UiText.HOME_SECTIONS to "Startsidans avsnitt",
        UiText.DEFAULTS to "Standardvärden",
        UiText.RESTORE_TITLE to "Återställ standardinställningar",
        UiText.RESTORE_HINT to "Återställ tema, färger, bakgrund, låttexter, uppspelning och kortkommandon till fabriksinställningar; servrar, bibliotek, favoriter, spellistor och radio behålls",
        UiText.RESTORE_BUTTON to "Återställ standard",
        UiText.RESTORE_DIALOG_TITLE to "Återställ standardinställningar?",
        UiText.RESTORE_DIALOG_BODY to "Tema, färger, bakgrund, låttexter, uppspelning och kortkommandon återställs till fabriksinställningar. Servrar, bibliotek, favoriter, spellistor och radio behålls; uppspelningshistorik, kö och cacheinställningar rensas. Åtgärden kan inte ångras.",
        UiText.RESTORE_CONFIRM to "Återställ",
        UiText.CANCEL to "Avbryt",
    ),
)
