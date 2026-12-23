package aurora.core.i18n

import kotlinx.serialization.Serializable
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

@Serializable
enum class SidebarIconStyle {
    COLORED,
    MONOCHROME,
    THEME,
}

internal fun SidebarIconStyle.text() = when (this) {
    SidebarIconStyle.COLORED -> tr("彩色图标", "Colour icons")
    SidebarIconStyle.MONOCHROME -> tr("单色图标", "Monochrome icons")
    SidebarIconStyle.THEME -> tr("主题色图标", "Theme-colour icons")
}

internal enum class Page {
    HOME,
    SEARCH,
    PLAYING,
    TOGETHER,
    LOCAL,
    REMOTE,
    ONLINE_LIBRARY,
    RADIOS,
    AMBIENT,
    STARS,
    LISTS,
    RECENT,
    STATS,
    OFFLINE_CACHE,
    QUICK_PLAYLISTS,
    PREFS,
}

internal fun Loop.text() = when (this) {
    Loop.OFF -> tr("顺序播放", "Play in order")
    Loop.ALL -> tr("列表循环", "Repeat list")
    Loop.ONE -> tr("单曲循环", "Repeat one")
}
