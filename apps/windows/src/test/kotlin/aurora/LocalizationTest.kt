package aurora

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class LocalizationTest {
    @Test fun everyLocaleHasEveryMigratedString() {
        for (language in Language.entries) {
            L.language = language
            for (key in uiTextKeys + navigationTextKeys + settingsTextKeys + playbackTextKeys +
                playbackCacheTextKeys + playbackCacheHintTextKeys + playbackCacheUiTextKeys +
                playerLyricTextKeys + lyricMoreTextKeys + lyricHintTextKeys + lyricSourceTextKeys +
                lyricSourceMoreTextKeys + lyricSourceDialogTextKeys + shortcutSettingsTextKeys +
                shortcutActionTextKeys + shortcutDialogTextKeys + appearanceTextKeys + interactionColorTextKeys +
                appearanceBackgroundTextKeys + appearanceBackgroundHintTextKeys + backgroundExtraTextKeys +
                appearanceOptionTextKeys) {
                assertTrue(hasTranslation(language, key), "${language.code} is missing $key")
                assertTrue(t(key).isNotBlank(), "${language.code} rendered an empty $key")
            }
        }
        L.language = Language.CHINESE
    }

    @Test fun localeSelectionIsUniqueAndCoversAllRequestedLanguages() {
        val codes = Language.entries.map { it.code }
        assertEquals(19, codes.size, "expected the 19 requested locales")
        assertEquals(codes.size, codes.distinct().size, "locale codes must be unique")
        assertTrue(codes.containsAll(listOf(
            "zh-CN", "zh-TW", "zh-HK", "en", "de", "fr", "ru", "es",
            "pt-PT", "pt-BR", "ja", "ko", "nl", "it", "pl", "uk", "cs", "sv", "hu",
        )))
    }

    @Test fun everyTemplateKeepsItsPlaceholderCount() {
        val missing = mutableListOf<String>()
        for (language in Language.entries) {
            for ((key, value) in machineStringsFor(language)) {
                val expected = Regex("%[ds]").findAll(key).count()
                if (expected == 0) continue
                val actual = Regex("%[ds]").findAll(value).count()
                if (expected != actual) missing += "${language.code}: $key -> $value"
            }
        }
        assertTrue(missing.isEmpty(), "placeholder mismatches:\n" + missing.take(80).joinToString("\n"))
    }

    @Test fun machineBaselineCoversEveryLocaleAndHasRegionalVariants() {
        val expected = machineStringsFor(Language.GERMAN).size
        assertTrue(expected >= 950, "machine baseline missing: $expected")
        for (language in Language.entries) {
            if (language == Language.CHINESE || language == Language.ENGLISH) continue
            val table = machineStringsFor(language)
            assertEquals(expected, table.size, "incomplete ${language.code}")
            assertTrue(table.values.none { it.isBlank() }, "blank value in ${language.code}")
        }
        assertNotEquals(
            machineStringsFor(Language.TRADITIONAL_TW),
            machineStringsFor(Language.TRADITIONAL_HK),
        )
        assertNotEquals(
            machineStringsFor(Language.PORTUGUESE_PT),
            machineStringsFor(Language.PORTUGUESE_BR),
        )
    }

    @Test fun machineBaselineKeepsProductNamesAndControlTokensIntact() {
        val brands = listOf(
            "Aurora Music", "Aurora Native", "Jellyfin", "Emby", "Subsonic", "Navidrome",
            "WASAPI", "ASIO", "DoP", "DSD", "FLAC", "GitHub", "LRCLIB", "LrcAPI",
        )
        for (language in Language.entries) {
            for ((key, value) in machineStringsFor(language)) {
                assertTrue("[[" !in value && "@@@" !in value, "${language.code}: $key")
                for (brand in brands) {
                    if (key.contains(brand)) {
                        assertTrue(value.contains(brand), "${language.code}: $key -> $value")
                    }
                }
            }
        }
    }

    @Test fun countAndProgressTemplatesKeepPlaceholders() {
        val templates = listOf(
            "All %d", "Added %d songs to “%s”", "Created local playlist “%s” with %d songs",
            "Added %d songs to server playlist “%s”", "Created server playlist “%s” with %d songs",
            "Add %d songs to a playlist", "%d selected", "Remove %d selected songs?",
            "%d results", "Downloading %d/%d: %s", "Saved %d/%d songs to %s",
            "Page %d", "%d songs", "%d file(s): ", "%d playlists", "Delete %d playlists?",
            "Deleted %d playlists", "Added %d song(s) to the queue", "%d episodes",
            "Queued %d uploads", "%d device(s) found.",
            "%d device(s) found; choose one and enter its pairing code.",
            "Collapse (%d accounts)", "Show %d more accounts", "Favourites %d",
            " · %d favourites", " · %d shown", "%d channels", "Removed %d stale song records",
            "Removed %d songs from the server playlist", "%d missing",
            "%d temporarily inaccessible (offline servers are never purged)", "%d online",
            "Connection lost; reconnecting %d/%d…",
            "Server connection lost; retrying in %ds (%d/%d)…",
            "Local %d", " · %d server",
            "%d local songs · folders are rescanned on start-up or when reconnected",
            "Connected servers: %s · %d songs · %s albums · %s playlists",
            "”, %d songs", "%ds", "%dm", "Version %s available", "Install v%s",
            "%d account(s) use an independent device token; %d Subsonic account(s) have no token.",
            "Authorization complete; %d account(s) received.",
            "Authorization result: %d imported, %d skipped, %d failed",
            "Import: %d imported, %d skipped, %d failed",
            "Connected; sample returned %d lines",
            "%s wants to share accounts", "Authorization request from %s.",
            "Delete playlist “%s”?", "From: %s", "Joined “%s”.", "LAN · creator %s",
            "No songs match “%s”", "Paused at %s", "Receive from %s",
            "Remove track %d, “%s”, from “%s”.",
            "Remove “%s” from the room? Its access and synchronized playback stop immediately.",
            "Security code: %s (shown on the other device)",
            "Security code: %s (must match the other device)",
            "Selected: %s", "Share from this device to %s",
            "Songs under “%s” will be removed from the player library; no music files on disk are deleted.",
            "This removes “%s” and its saved credential from the player; no music, playlists or other server data are deleted.",
            "“%s” will be removed from My radio; the stream and other data are unaffected.",
            "Cover: %s", "   ·  %d songs", " · %d songs", "%s remaining",
            "Category: %s", "Legacy lyric source %d",
            "Invalid release version: %s", "Update download failed: HTTP %d",
            "Update download redirected to an untrusted source: %s",
            "Download failed: HTTP %d", "Write failed (HTTP %d)",
            "SMB connection failed (error %d)", "SFTP error %d",
            "Response is too large: %s", "Subsonic %s failed (%s)",
            "Login failed: HTTP %d", "Quick Connect is unavailable: HTTP %d",
            "Quick Connect login failed: HTTP %d", "%s albums", "%s songs",
            "Folder is unavailable: %s", "%s: could not read tags (%s)",
            "Server %d", "Scanned “%s”, %d songs", "Added %d songs to the queue",
            "Detected %s. This version only supports Subsonic / OpenSubsonic (Navidrome, Gonic, Airsonic, Ampache and similar); support for %s is not implemented yet, so sign-in is unavailable.",
        )
        for (language in Language.entries) {
            val table = machineStringsFor(language)
            if (table.isEmpty()) continue
            for (key in templates) {
                val value = table[key]
                assertTrue(!value.isNullOrBlank(), "${language.code}: $key")
                assertEquals(
                    Regex("%[ds]").findAll(key).count(),
                    Regex("%[ds]").findAll(value!!).count(),
                    "${language.code}: $key -> $value",
                )
            }
        }
        val previous = L.language
        try {
            L.language = Language.GERMAN
            assertEquals("3 Lieder", tf("%d 首", "%d songs", 3))
        } finally {
            L.language = previous
        }
    }

    @Test fun formerlyHardcodedUiStringsAreLocalized() {
        val keys = listOf(
            "Album art", "No lyrics", "Default settings restored; server accounts, library, favourites and playlists were kept",
            "Missing playback component; extract or reinstall the full package",
            "Could not open the track; check the file or server",
            "Lyric source must be an http/https address",
            "Lyric source address cannot contain credentials, query parameters or fragments",
            "Space",
        )
        for (language in Language.entries) {
            if (language == Language.CHINESE || language == Language.ENGLISH) continue
            for (key in keys) assertTrue(hasTranslation(language, key), "${language.code}: $key")
        }
    }

    @Test fun machineBaselineFeedsTheRuntimeLookup() {
        val previous = L.language
        try {
            L.language = Language.GERMAN
            val value = lookupString("No connected server account")
            assertTrue(!value.isNullOrBlank())
            assertNotEquals("No connected server account", value)
        } finally {
            L.language = previous
        }
    }

    @Test fun resourceTablesDoNotAssignDifferentMeaningsToTheSameKey() {
        assertEquals(emptyList(), conflictingTranslationKeys())
    }

    @Test fun legacyTwoLanguageCallsResolveThroughTheGlobalTables() {
        val previous = L.language
        try {
            L.language = Language.GERMAN
            assertEquals("Oberfläche", tr("界面", "Interface"))
            assertEquals("__missing_key__", tr("中文占位", "__missing_key__"))
            L.language = Language.CHINESE
            assertEquals("界面", tr("界面", "Interface"))
            assertEquals("中文占位", tr("中文占位", "__missing_key__"))
        } finally {
            L.language = previous
        }
    }

    @Test fun regionalVariantsAreActuallyDifferent() {
        L.language = Language.TRADITIONAL_TW
        val tw = uiTextKeys.associateWith(::t)
        L.language = Language.TRADITIONAL_HK
        val hk = uiTextKeys.associateWith(::t)
        L.language = Language.PORTUGUESE_PT
        val pt = uiTextKeys.associateWith(::t)
        L.language = Language.PORTUGUESE_BR
        val br = uiTextKeys.associateWith(::t)
        assertTrue(tw != hk, "zh-TW and zh-HK need distinct wording")
        assertTrue(pt != br, "pt-PT and pt-BR need distinct wording")
        L.language = Language.CHINESE
    }
}
