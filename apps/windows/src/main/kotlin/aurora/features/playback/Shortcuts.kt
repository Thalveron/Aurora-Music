package aurora.features.playback

import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*

/**
 * One user-visible global shortcut. The persisted value is a canonical string such as
 * "Ctrl+Shift+Right"; an empty/absent session entry means [defaultKeys].
 */
internal enum class ShortcutAction(val id: String, val pageIndex: Int = -1) {
    PLAY_PAUSE("playPause"),
    NEXT("next"),
    PREVIOUS("previous"),
    SEEK_FORWARD("seekForward"),
    SEEK_BACK("seekBack"),
    VOLUME_UP("volumeUp"),
    VOLUME_DOWN("volumeDown"),
    MUTE("mute"),
    SHUFFLE("shuffle"),
    LOOP("loop"),
    SEARCH("search"),
    DESKTOP_LYRICS("desktopLyrics"),
    LOCK_LYRICS("lockLyrics"),
    TOGGLE_WINDOW("toggleWindow"),
    SETTINGS("settings"),
    HELP("help"),
    PAGE_1("page1", 0), PAGE_2("page2", 1), PAGE_3("page3", 2),
    PAGE_4("page4", 3), PAGE_5("page5", 4), PAGE_6("page6", 5),
    PAGE_7("page7", 6), PAGE_8("page8", 7), PAGE_9("page9", 8),
}

internal val defaultKeys: Map<ShortcutAction, String> = mapOf(
    ShortcutAction.PLAY_PAUSE to "Space",
    ShortcutAction.NEXT to "Ctrl+Right",
    ShortcutAction.PREVIOUS to "Ctrl+Left",
    ShortcutAction.SEEK_FORWARD to "Right",
    ShortcutAction.SEEK_BACK to "Left",
    ShortcutAction.VOLUME_UP to "Ctrl+Up",
    ShortcutAction.VOLUME_DOWN to "Ctrl+Down",
    ShortcutAction.MUTE to "Ctrl+M",
    ShortcutAction.SHUFFLE to "Ctrl+S",
    ShortcutAction.LOOP to "Ctrl+R",
    ShortcutAction.SEARCH to "Ctrl+F",
    ShortcutAction.DESKTOP_LYRICS to "Ctrl+L",
    ShortcutAction.LOCK_LYRICS to "Ctrl+Shift+L",
    ShortcutAction.TOGGLE_WINDOW to "Ctrl+Alt+Q",
    ShortcutAction.SETTINGS to "Ctrl+,",
    ShortcutAction.HELP to "F1",
    ShortcutAction.PAGE_1 to "Ctrl+1", ShortcutAction.PAGE_2 to "Ctrl+2",
    ShortcutAction.PAGE_3 to "Ctrl+3", ShortcutAction.PAGE_4 to "Ctrl+4",
    ShortcutAction.PAGE_5 to "Ctrl+5", ShortcutAction.PAGE_6 to "Ctrl+6",
    ShortcutAction.PAGE_7 to "Ctrl+7", ShortcutAction.PAGE_8 to "Ctrl+8",
    ShortcutAction.PAGE_9 to "Ctrl+9",
)

internal fun ShortcutAction.text(): String = when (this) {
    ShortcutAction.PLAY_PAUSE -> t("Play / pause")
    ShortcutAction.NEXT -> t("Next track")
    ShortcutAction.PREVIOUS -> t("Previous track")
    ShortcutAction.SEEK_FORWARD -> t("Seek forward 5s")
    ShortcutAction.SEEK_BACK -> t("Seek back 5s")
    ShortcutAction.VOLUME_UP -> t("Volume up")
    ShortcutAction.VOLUME_DOWN -> t("Volume down")
    ShortcutAction.MUTE -> t("Mute / unmute")
    ShortcutAction.SHUFFLE -> t("Toggle shuffle")
    ShortcutAction.LOOP -> t("Cycle repeat mode")
    ShortcutAction.SEARCH -> t("Search shortcut")
    ShortcutAction.DESKTOP_LYRICS -> t("Toggle desktop lyrics")
    ShortcutAction.LOCK_LYRICS -> t("Lock desktop lyrics")
    ShortcutAction.TOGGLE_WINDOW -> t("Show / hide main window")
    ShortcutAction.SETTINGS -> t("Settings")
    ShortcutAction.HELP -> t("Shortcut help")
    ShortcutAction.PAGE_1, ShortcutAction.PAGE_2, ShortcutAction.PAGE_3,
    ShortcutAction.PAGE_4, ShortcutAction.PAGE_5, ShortcutAction.PAGE_6,
    ShortcutAction.PAGE_7, ShortcutAction.PAGE_8, ShortcutAction.PAGE_9 ->
        t("Switch to sidebar page %d").replace("%d", (pageIndex + 1).toString())
}
