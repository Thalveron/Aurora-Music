using System.Collections.Generic;
using System.Linq;
using AuroraWinUI.Core;

namespace AuroraWinUI.Features.Shell;

public sealed record RouteDefinition(
    string Key,
    string LabelKey,
    string Kind,
    FeatureStatus Status,
    string NoteZh = "",
    string NoteEn = "",
    string? Parent = null);

public sealed record NavEntry(
    string Route,
    string LabelKey,
    string Glyph,
    string IconColor,
    FeatureStatus Status,
    bool Enabled = true,
    string? DisabledHintKey = null,
    bool DefaultVisible = true,
    bool CircleIcon = false,
    string? IconColorDark = null,
    string? VectorIconKey = null);

public sealed record NavGroup(string? HeaderKey, IReadOnlyList<NavEntry> Items);

/// <summary>
/// The single source of truth for navigation. Sidebar, settings visibility management,
/// labels, colors, order and defaults all consume this registry; no other file may define
/// its own menu list.
/// </summary>
public static class NavigationRegistry
{
    public static NavEntry SettingsEntry { get; } = new(
        "settings", "Settings", "\uE713", "#5B6BFF", FeatureStatus.BusinessConnected,
        IconColorDark: "#8594FF");

    public static IReadOnlyList<NavGroup> Groups { get; } = new List<NavGroup>
    {
        new(null, new[]
        {
            new NavEntry("home", "Home", "\uE80F", "#257AFD", FeatureStatus.BusinessConnected,
                IconColorDark: "#5CA8FF"),
            new NavEntry("search", "Search", "\uE721", "#009FD9", FeatureStatus.BusinessConnected,
                IconColorDark: "#38CFFF"),
            new NavEntry("playing", "Now playing", "\uE768", "#8B3DFF", FeatureStatus.BusinessConnected,
                IconColorDark: "#B37BFF", VectorIconKey: "playing"),
            new NavEntry("together", "Listen together", "\uE7F6", "#F5761A", FeatureStatus.BusinessConnected,
                IconColorDark: "#FF9F4A"),
        }),
        new("My music", new[]
        {
            new NavEntry("local", "Local music", "\uE8F1", "#12B76A", FeatureStatus.BusinessConnected,
                IconColorDark: "#3EE08F", VectorIconKey: "local"),
            new NavEntry("servers", "Music servers", "\uE753", "#2E6BFF", FeatureStatus.UiMigrated,
                IconColorDark: "#689BFF"),
            new NavEntry("stars", "Favorites", "\uE00B", "#F43F7A", FeatureStatus.UiMigrated,
                IconColorDark: "#FF6E9C"),
            new NavEntry("lists", "My playlists", "\uE8FD", "#0EA89B", FeatureStatus.BusinessConnected,
                IconColorDark: "#2EE2D0", VectorIconKey: "lists"),
            new NavEntry("recent", "Recent plays", "\uE81C", "#F59E0B", FeatureStatus.BusinessConnected,
                IconColorDark: "#FBBF24", VectorIconKey: "recent"),
            new NavEntry("stats", "Listening stats", "\uE9D9", "#8B5CF6", FeatureStatus.BusinessConnected,
                IconColorDark: "#A78BFA", VectorIconKey: "stats"),
            new NavEntry("offlineCache", "Offline cache & downloads", "\uE896", "#0EA5E9", FeatureStatus.BusinessConnected,
                IconColorDark: "#38BDF8", VectorIconKey: "offlineCache"),
        }),
        new("Online music", new[]
        {
            new NavEntry("onlineLibrary", "Online library", "\uE774", "#0EA5E9", FeatureStatus.BusinessConnected,
                IconColorDark: "#4CC9FF", VectorIconKey: "onlineLibrary"),
            new NavEntry("radios", "Radio", "\uE939", "#9333EA", FeatureStatus.BusinessConnected,
                IconColorDark: "#C075FF", VectorIconKey: "radios"),
            new NavEntry("ambient", "Ambient sounds", "\uE708", "#10B981", FeatureStatus.BusinessConnected,
                IconColorDark: "#34D399", VectorIconKey: "ambient"),
        }),
    };

    public static IEnumerable<NavEntry> AllEntries => Groups.SelectMany(group => group.Items);

    /// <summary>Every page, tab, detail and dialog the old client exposed.</summary>
    public static IReadOnlyList<RouteDefinition> Routes { get; } = new List<RouteDefinition>
    {
        new("home", "Home", "page", FeatureStatus.BusinessConnected,
            "四个首页栏目（随机推荐/最近添加/最近播放/最常播放）、专辑网格、播放全部已接入真实数据；专辑详情页待迁移。",
            "All four home sections, the album grid and play-all use real data; album detail is pending."),
        new("search", "Search", "page", FeatureStatus.BusinessConnected,
            "已接入本地 + 服务器 + 收藏 + 歌单搜索；原版的专辑/歌手分组与搜索历史尚未迁移。",
            "搜索覆盖歌曲/专辑/艺术家分组、搜索历史与详情跳转；歌词/听歌识曲和更细的来源筛选仍待迁移。"),
        new("playing", "Now playing", "page", FeatureStatus.BusinessConnected,
            "正在播放页已迁移：大封面、曲目信息、播放控制、进度/音量、队列；歌词加载链路与桌面歌词入口尚未迁移。",
            "Now playing has cover, metadata, transport, progress/volume and queue; lyrics and desktop lyrics remain pending."),
        new("together", "Listen together", "page", FeatureStatus.BusinessConnected,
            "创建/加入房间、邀请复制、附近发现、成员与审批、房间播放状态已接通；聊天、队列编辑和完整房间设置未迁移。",
            "Room create/join, invite copy, nearby discovery, members/approval and room playback state work; chat, queue editing and full room settings are pending."),
        new("local", "Local music", "page", FeatureStatus.BusinessConnected,
            "歌曲/专辑/艺术家列表、筛选、播放全部与扫描文件夹已接入；歌曲详情、右键菜单、多选和排序待迁移。",
            "Songs/albums/artists, filtering, play-all and folder scan work; details, context menus, multi-select and sorting are pending."),
        new("servers", "Music servers", "page", FeatureStatus.UiMigrated,
            "推荐/全部歌曲/专辑/艺术家/服务器收藏/服务器歌单/服务器电台已迁移；歌手页、上传和分页仍未迁移。",
            "Recommendations, songs, albums, artists, server favorites, playlists and radio are migrated; artist pages, upload and paging remain."),
        new("onlineLibrary", "Online library", "page", FeatureStatus.BusinessConnected,
            "多协议在线曲库插件浏览与搜索；不内置第三方音源。",
            "Multi-protocol online music library powered by user-installed plugins; no built-in sources."),
        new("recent", "Recent plays", "page", FeatureStatus.BusinessConnected,
            "汇总本地、服务器、电台与插件的最近播放记录，支持搜索筛选、点击播放与清空历史。",
            "Recent playback history across local, server, radio and plugin sources with search, play and clear."),
        new("stats", "Listening stats", "page", FeatureStatus.BusinessConnected,
            "按本周/本月/全部统计播放次数、听歌时长、常听曲目与常听歌手。",
            "Listening statistics for this week, this month, and all time with top songs and top artists."),
        new("offlineCache", "Offline cache & downloads", "page", FeatureStatus.BusinessConnected,
            "管理音频缓存、封面缓存与已下载音频文件，支持安全清理、排序、播放与定位文件夹。",
            "Manage audio cache, artwork cache, and downloaded tracks with safe cleanup, sorting, and playback."),
        new("radios", "Radio", "page", FeatureStatus.BusinessConnected,
            "发现/我的电台、8 个分类、直播电台、播客单集与播放已接通真实数据；收藏管理、编辑电台和下载仍未迁移。",
            "Discover/my radio, eight categories, live stations, podcast episodes and playback use real data; favorites management, station editing and downloads are pending."),
        new("ambient", "Ambient sounds", "page", FeatureStatus.BusinessConnected,
            "内置轻量实时程序合成白噪音与自然氛围音多轨混音，支持场景预设与倒计时自动关闭。",
            "Lightweight real-time procedural white noise and ambient soundscape mixer with scene presets and auto-stop timer."),
        new("stars", "Favorites", "page", FeatureStatus.UiMigrated,
            "目前只有收藏歌曲列表；原版分组、专辑/歌手视图和多选操作待迁移。",
            "Only the favorites song list exists; grouped/album/artist views and multi-select are pending."),
        new("lists", "My playlists", "page", FeatureStatus.BusinessConnected,
            "本地歌单列表、创建、重命名、删除与打开详情已接通；添加歌曲、排序、公开私密和服务端歌单仍待迁移。",
            "Local playlist list, create, rename, delete and detail opening work; adding songs, reorder, visibility and server playlists are pending."),
        new("queue", "Queue", "page", FeatureStatus.BusinessConnected,
            "完整队列页面：播放、上移/下移、移除、清空；历史记录与拖拽排序未迁移。",
            "Full queue page with play, move up/down, remove and clear; history and drag reorder are pending."),
        new("local.songs", "Songs", "tab", FeatureStatus.BusinessConnected),
        new("local.albums", "Albums", "tab", FeatureStatus.BusinessConnected),
        new("local.artists", "Artists", "tab", FeatureStatus.BusinessConnected),
        new("servers.songs", "Songs", "tab", FeatureStatus.BusinessConnected),
        new("servers.albums", "Albums", "tab", FeatureStatus.BusinessConnected),
        new("servers.artists", "Artists", "tab", FeatureStatus.BusinessConnected),
        new("servers.recommended", "Recommended", "tab", FeatureStatus.BusinessConnected),
        new("servers.playlists", "Playlists", "tab", FeatureStatus.BusinessConnected),
        new("servers.favorites", "Favorites", "tab", FeatureStatus.BusinessConnected),
        new("servers.radios", "Radio", "tab", FeatureStatus.BusinessConnected),
        new("album", "Album", "detail", FeatureStatus.BusinessConnected,
            "专辑详情已迁移：真实歌曲列表、播放全部、单曲播放与返回；收藏/下载/编辑等服务器操作未迁移。",
            "Album detail has real songs, play-all, per-song playback and back; favorite/download/edit are pending."),
        new("artist", "Artist", "detail", FeatureStatus.BusinessConnected,
            "艺术家详情已迁移：真实歌曲列表、播放全部、单曲播放与返回；简介/收藏等未迁移。",
            "Artist detail has real songs, play-all, playback and back; biography/favorite are pending."),
        new("playlist", "Playlist", "detail", FeatureStatus.BusinessConnected),
        new("podcast", "Podcast", "detail", FeatureStatus.BusinessConnected),
        new("track.details", "Track details", "dialog", FeatureStatus.UiMigrated),
        new("track.addToPlaylist", "Add to playlist", "dialog", FeatureStatus.UiMigrated),
        new("track.batchAdd", "Batch add to playlist", "dialog", FeatureStatus.UiMigrated),
        new("account.connect", "Connect server", "dialog", FeatureStatus.UiMigrated),
        new("account.upload", "Upload to server", "dialog", FeatureStatus.UiMigrated),
        new("account.deviceAuth", "Device authorization", "dialog", FeatureStatus.UiMigrated),
        new("lan.pairing", "LAN pairing", "dialog", FeatureStatus.UiMigrated),
        new("lyrics.sources", "Lyric sources", "dialog", FeatureStatus.UiMigrated),
        new("lyrics.color", "Lyric colors", "dialog", FeatureStatus.UiMigrated),
        new("update", "About & updates", "dialog", FeatureStatus.UiMigrated),
        new("tray", "Tray menu", "menu", FeatureStatus.UiMigrated),
        new("desktop.lyrics", "Desktop lyrics", "window", FeatureStatus.UiMigrated),
        new("menu.song", "Song actions", "menu", FeatureStatus.UiMigrated,
            "下一首播放、加入队列、查看详细、添加到歌单、上传、移出歌单等歌曲菜单尚未迁移。",
            "Play next, add to queue, details, add to playlist, upload and remove actions are pending."),
        new("menu.columns", "Song columns", "menu", FeatureStatus.UiMigrated),
        new("menu.playlist", "Playlist actions", "menu", FeatureStatus.UiMigrated),
        new("menu.radio", "Radio actions", "menu", FeatureStatus.UiMigrated),
        new("menu.account", "Server account actions", "menu", FeatureStatus.UiMigrated),
        new("menu.sort", "Sort and view", "menu", FeatureStatus.UiMigrated),
        new("menu.multiSelect", "Multi-select", "menu", FeatureStatus.UiMigrated),
        new("shortcuts", "Shortcuts", "feature", FeatureStatus.UiMigrated,
            "22 个可编辑快捷键、冲突检测、恢复默认、快捷键帮助与媒体键均未迁移。",
            "The 22 editable shortcuts, conflict detection, reset, help and media keys are pending."),
        new("feature.desktopLyrics", "Desktop lyrics window", "feature", FeatureStatus.UiMigrated),
        new("feature.tray", "Tray and close-to-tray", "feature", FeatureStatus.UiMigrated),
        new("feature.togetherHost", "Together hosting", "feature", FeatureStatus.BusinessConnected),
        new("feature.uploadChannels", "Upload channels", "feature", FeatureStatus.UiMigrated),
        new("feature.onlineLyrics", "Online lyrics matching", "feature", FeatureStatus.UiMigrated),
        new("feature.videoBackground", "Video background", "feature", FeatureStatus.NotMigrated),
        new("feature.deviceAuth", "Device authorization", "feature", FeatureStatus.UiMigrated),
        new("feature.diagnostics", "Advanced diagnostics", "feature", FeatureStatus.UiMigrated),
        new("feature.playbackCache", "Playback cache", "feature", FeatureStatus.UiMigrated),
        new("feature.lostSongs", "Missing song scan", "feature", FeatureStatus.UiMigrated),
        new("settings.general", "General", "settings", FeatureStatus.UiMigrated),
        new("settings.sources", "Sources", "settings", FeatureStatus.UiMigrated),
        new("settings.plugins", "Plugin management", "settings", FeatureStatus.BusinessConnected),
        new("settings.engine", "Engine", "settings", FeatureStatus.UiMigrated),
        new("settings.playback", "Playback", "settings", FeatureStatus.UiMigrated),
        new("settings.lyrics", "Lyrics", "settings", FeatureStatus.UiMigrated),
        new("settings.appearance", "Appearance", "settings", FeatureStatus.BusinessConnected),
        new("settings.shortcuts", "Shortcuts", "settings", FeatureStatus.UiMigrated),
        new("settings.about", "About & updates", "settings", FeatureStatus.UiMigrated),
    };

    public static RouteDefinition? Find(string route) => Routes.FirstOrDefault(r => r.Key == route);

    public static FeatureStatus StatusOf(string route) => Find(route)?.Status ?? FeatureStatus.NotMigrated;

    public static string NoteOf(string route)
    {
        var definition = Find(route);
        if (definition is null) return "";
        return LocalizationService.IsChinese ? definition.NoteZh : definition.NoteEn;
    }
}
