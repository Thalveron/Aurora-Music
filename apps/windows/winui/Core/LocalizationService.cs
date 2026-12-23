using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>Migration state for every feature, page, menu entry and setting.</summary>
public enum FeatureStatus
{
    NotMigrated,
    UiMigrated,
    BusinessConnected,
    Verified,
}

/// <summary>
/// Global localization service for the WinUI client.
/// Synchronously initializes from bundled i18n JSON files before MainWindow is created
/// (respecting saved preference or mapping Windows system language to the 19 supported locales)
/// so cold start never flashes English.
/// </summary>
public static class LocalizationService
{
    private static readonly Dictionary<string, string> Strings = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string Zh, string En)> UiOnly = new(StringComparer.Ordinal)
    {
        ["Not available"] = ("暂未开放", "Not available"),
        ["Not migrated"] = ("未迁移", "Not migrated"),
        ["UI migrated"] = ("界面已迁移", "UI migrated"),
        ["Business connected"] = ("业务已接入", "Business connected"),
        ["Verified"] = ("已验证", "Verified"),
        ["Migration status"] = ("迁移状态", "Migration status"),
        ["Migration in progress"] = ("迁移中", "Migration in progress"),
        ["Planned capabilities"] = ("计划功能", "Planned capabilities"),
        ["This page is being migrated"] = ("该页面正在迁移", "This page is being migrated"),
        ["Feature inventory"] = ("功能清单", "Feature inventory"),
        ["Current status"] = ("当前状态", "Current status"),
        ["Back to home"] = ("返回首页", "Back to home"),
        ["Page"] = ("页面", "Page"),
        ["Route"] = ("路由", "Route"),
        ["Status"] = ("状态", "Status"),
        ["Temporary page"] = ("临时页面", "Temporary page"),
        ["Migration ledger hint"] = (
            "全部菜单、页面、弹窗与设置项的登记状态；未迁移项仍保留入口。",
            "Every menu, page, dialog and setting is registered; unmigrated entries stay visible."),
        ["Status meaning"] = (
            "状态含义：未迁移 → 界面已迁移 → 业务已接入 → 已验证。",
            "Status: Not migrated → UI migrated → Business connected → Verified."),
        ["Settings inventory"] = ("设置清单", "Settings inventory"),
        ["Back to settings"] = ("返回设置", "Back to settings"),
        ["Categories"] = ("分类", "categories"),
        ["Items"] = ("项", "items"),
        ["Current"] = ("当前", "Current"),
        ["Default"] = ("默认", "Default"),
        ["Field"] = ("字段", "Field"),
        ["Options"] = ("选项", "Options"),
        ["Applied by"] = ("生效", "Applied by"),
        ["Conditions"] = ("条件", "Conditions"),
        ["Settings definition source"] = ("设置定义源", "Settings definition source"),
        ["Settings inventory missing"] = ("设置清单文件缺失", "Settings inventory file is missing"),
        ["Search subtitle"] = ("搜索本地音乐、服务器、收藏与歌单", "Search local music, servers, favorites and playlists"),
        ["Playlists subtitle"] = ("本地与服务器歌单", "Local & server playlists"),
        ["Local subtitle"] = ("本地文件夹中的歌曲", "Songs in your local folders"),
        ["Local empty hint"] = ("这里还没有本地歌曲，点击右上角「扫描文件夹」或在设置中添加音乐文件夹。",
            "No local songs yet. Click \"Scan folder\" above or add a music folder in Settings."),
        ["Scanning…"] = ("正在扫描…", "Scanning…"),
        ["Local scan finished"] = ("本地扫描完成", "Local scan finished"),
        ["Local scan failed: "] = ("本地扫描失败：", "Local scan failed: "),
        ["Favorites subtitle"] = ("收藏的歌曲", "Your favorite songs"),
        ["Favorites empty hint"] = ("还没有收藏的内容，点击歌曲旁的爱心即可加入收藏。",
            "No favorites yet. Click the heart icon next to any song to add it here."),
        ["Unfavorite"] = ("取消收藏", "Unfavorite"),
        ["Track crossfade"] = ("切歌淡入淡出", "Track fade-in / fade-out"),
        ["Crossfade duration"] = ("淡入淡出时长", "Fade duration"),
        ["Live now"] = ("直播中", "LIVE"),
        ["Radio subtitle"] = ("直播电台与中文播客", "Live stations & podcasts"),
        ["My radio"] = ("我的电台", "My radio"),
        ["Live radio"] = ("直播电台", "Live radio"),
        ["Podcasts"] = ("播客", "Podcasts"),
        ["Saved podcasts"] = ("收藏播客", "Saved podcasts"),
        ["Add radio station"] = ("添加电台", "Add station"),
        ["Back to podcasts"] = ("返回播客列表", "Back to podcasts"),
        ["My music"] = ("我的音乐", "My music"),
        ["Default sort"] = ("默认排序", "Default sort"),
        ["Load more"] = ("加载更多", "Load more"),
        ["Scan folder"] = ("扫描文件夹", "Scan folder"),
        ["Search in current list"] = ("在当前列表中搜索", "Search in current list"),
        ["Unknown track"] = ("未知歌曲", "Unknown track"),
        ["Server · "] = ("服务器 · ", "Server · "),
        ["e.g. Late night drive"] = ("例如：深夜通勤", "e.g. Late night drive"),
        ["Save to"] = ("保存位置", "Save to"),
        ["Online music"] = ("在线音乐", "Online music"),
        ["Play all"] = ("播放全部", "Play all"),
        ["Refresh"] = ("刷新", "Refresh"),
        ["Refreshing…"] = ("正在刷新…", "Refreshing…"),
        ["Home refreshed"] = ("首页已刷新", "Home refreshed"),
        ["Home refresh failed: "] = ("首页刷新失败：", "Home refresh failed: "),
        ["Playing now"] = ("正在播放", "Playing now"),
        ["Continue on this device"] = ("在此设备继续", "Continue on this device"),
        ["Dismiss handoff"] = ("忽略此次接力提示", "Dismiss handoff"),
        ["Supported extensions"] = ("支持的扩展名", "Supported extensions"),
        ["No extensions reported"] = ("不支持 / 未获取", "Not supported / not reported"),
        ["View artist"] = ("查看艺人", "View artist"),
        ["About"] = ("关于", "About"),
        ["Show more"] = ("展开更多", "Show more"),
        ["{0} albums · {1} songs"] = ("{0} 张专辑 · {1} 首歌曲", "{0} albums · {1} songs"),
        ["{0} albums"] = ("{0} 张专辑", "{0} albums"),
        ["No remote subscriptions or updatable URL plugins"] = ("暂无已添加的远程订阅源或可更新的 URL 插件", "No remote subscriptions or updatable URL plugins"),
        ["Refresh subscriptions and remote URL plugins"] = ("刷新所有订阅清单及带远程更新地址的插件", "Refresh all subscriptions and plugins with remote update URLs"),
        ["Local plugin without remote update URL"] = ("该插件为本地文件导入，无远程更新地址", "Local file plugin without a remote update URL"),
        ["Refreshing subscriptions and remote plugins…"] = ("正在刷新订阅与远程插件…", "Refreshing subscriptions and remote plugins…"),
        ["Refreshed {0} subscription(s)/plugin(s) ({1} updated, {2} up to date), {3} failed"] = ("已刷新 {0} 个订阅/插件（更新 {1} 个，已是最新 {2} 个），失败 {3} 个", "Refreshed {0} subscription(s)/plugin(s) ({1} updated, {2} up to date), {3} failed"),
        ["Share"] = ("分享", "Share"),
        ["Share song"] = ("分享歌曲", "Share song"),
        ["Public access URL (for sharing)"] = ("公网访问地址（用于分享）", "Public access URL (for sharing)"),
        ["Share link expiry"] = ("链接有效期", "Link expiration"),
        ["Share expiry 24h"] = ("24 小时", "24 hours"),
        ["Share expiry 7d"] = ("7 天", "7 days"),
        ["Share expiry 30d"] = ("30 天", "30 days"),
        ["Share expiry permanent"] = ("永久", "Never expires"),
        ["Share LAN warning"] = ("当前连接为内网地址，外部好友无法打开。请填写可从公网访问的地址以生成可打开的分享链接。", "Current server uses a LAN address that friends outside your network cannot open. Enter a public URL to generate a reachable share link."),
        ["Remember as server public share URL"] = ("记住为该服务器公网分享地址", "Remember as this server's public share URL"),
        ["Share using public URL"] = ("将使用公网地址：{0}", "Will use public URL: {0}"),
        ["Create share link"] = ("生成分享链接", "Create share link"),
        ["Invalid public share URL"] = ("请输入有效的 http:// 或 https:// 公网地址", "Enter a valid http:// or https:// public URL"),
        ["Share failed"] = ("分享失败", "Share failed"),
        ["Share link created"] = ("分享链接已生成", "Share link created"),
        ["Share link copied"] = ("已自动复制到剪贴板", "Copied to clipboard"),
        ["Rate"] = ("评分", "Rate"),
        ["Rate 1 star"] = ("1 星", "1 star"),
        ["Rate 2 stars"] = ("2 星", "2 stars"),
        ["Rate 3 stars"] = ("3 星", "3 stars"),
        ["Rate 4 stars"] = ("4 星", "4 stars"),
        ["Rate 5 stars"] = ("5 星", "5 stars"),
        ["Clear rating"] = ("清除评分", "Clear rating"),
        ["Rating updated ({0})"] = ("评分已更新（{0}）", "Rating updated ({0})"),
        ["Rating cleared"] = ("已清除评分", "Rating cleared"),
        ["Rating failed"] = ("评分失败", "Rating failed"),
        ["Open in browser"] = ("在浏览器中打开", "Open in browser"),
        ["Copy link"] = ("复制链接", "Copy link"),
        ["Random picks"] = ("随机推荐", "Random picks"),
        ["Home sections"] = ("首页栏目", "Home sections"),
        ["Discover"] = ("发现电台", "Discover"),
        ["Server discover"] = ("随机发现", "Discover"),
        ["Recently added"] = ("最近添加", "Recently added"),
        ["Recently played"] = ("最近播放", "Recently played"),
        ["Most played"] = ("最常播放", "Most played"),
        ["Artist"] = ("艺术家", "Artist"),
        ["Home"] = ("首页", "Home"),
        ["My playlists"] = ("我的歌单", "My playlists"),
        ["Favorites"] = ("收藏", "Favorites"),
        ["Now playing"] = ("正在播放", "Now playing"),
        ["Download song"] = ("下载歌曲", "Download song"),
        ["Download"] = ("下载", "Download"),
        ["Searching..."] = ("正在搜索...", "Searching..."),
        ["Source local"] = ("本地", "Local"),
        ["Source server"] = ("服务器", "Server"),
        ["Search col song"] = ("歌曲", "Song"),
        ["Search col quality"] = ("音质", "Quality"),
        ["Search col source"] = ("来源", "Source"),
        ["Search col favorite"] = ("收藏", "Favorite"),
        ["Search col duration"] = ("时长", "Duration"),
        ["Plugin request timed out"] = ("请求超时，请检查网络或稍后重试", "Request timed out. Please check your network and try again."),
        ["Plugin no playable url"] = ("当前音源未返回可用直链", "No playable stream URL returned by current audio source"),
        ["Plugin network error"] = ("网络请求异常，请检查网络连接", "Network error while resolving stream URL"),
        ["Technical details"] = ("技术详情", "Technical details"),
        ["Online hot"] = ("在线热门", "Online Hot"),
        ["Downloading track"] = ("正在下载「{0}」…", "Downloading \"{0}\"…"),
        ["Downloaded with lyrics"] = ("下载完成（已保存歌词）", "Downloaded (with lyrics)"),
        ["Download succeeded"] = ("下载完成", "Download complete"),
        ["Download failed"] = ("下载失败", "Download failed"),
        ["Download failed: "] = ("下载失败：", "Download failed: "),
        ["Go to music search"] = ("前往音乐搜索", "Go to Music Search"),
        ["Click to view error details"] = ("点击查看脱敏错误摘要", "Click to view redacted error details"),
        ["Plugin no charts title"] = ("该插件暂无榜单推荐", "No charts available from this plugin"),
        ["Plugin no charts hint"] = ("可直接在上方输入歌名、歌手搜索，或前往音乐搜索聚合查找。", "Search by song or artist above, or use Music Search to search across all sources."),
        ["More actions"] = ("更多操作", "More actions"),
        ["Song details"] = ("歌曲详情", "Song details"),
        ["Add to playlist…"] = ("加入歌单…", "Add to playlist…"),
        ["Add to server playlist…"] = ("加入服务器歌单…", "Add to server playlist…"),
        ["Play next"] = ("下一首播放", "Play next"),
        ["Favorite / Unfavorite"] = ("收藏 / 取消收藏", "Favorite / Unfavorite"),
        ["Untimed lyrics · Scroll manually to read"] = ("当前歌词无时间轴，支持手动滚动阅读", "Untimed lyrics · Scroll manually to read"),
        ["Lyrics migration pending"] = ("歌词加载链路尚未迁移：本地内嵌、服务器与在线歌词将接入后端后显示。",
            "Lyrics loading (local, server and online sources) is not migrated yet."),
    };

    private static bool _initialized;

    public static string LanguageName { get; private set; } = "CHINESE";
    public static string LanguageCode { get; private set; } = "zh-CN";
    public static int Revision { get; private set; }
    public static event Action? Changed;

    public static bool IsChinese =>
        LanguageName.StartsWith("CHINESE", StringComparison.Ordinal) ||
        LanguageName.StartsWith("TRADITIONAL", StringComparison.Ordinal);

    /// <summary>
    /// Returns the single-character badge glyph for the QQ Music-style rounded-square
    /// desktop lyrics icon across all 19 supported locales.
    /// </summary>
    public static (string Glyph, bool IsCjk) DesktopLyricsBadgeGlyph()
    {
        var code = LanguageCode ?? "";
        if (code.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) return ("词", true);
        if (code.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            code.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            code.Equals("ja", StringComparison.OrdinalIgnoreCase))
        {
            return ("詞", true);
        }
        return ("L", false);
    }

    private static string LocaleCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusicWindows",
        "locale.txt");

    /// <summary>
    /// Synchronously resolves the startup language (saved user preference or Windows system language
    /// mapped to the 19 supported locales) and loads the bundled i18n JSON before MainWindow renders Frame 1.
    /// </summary>
    public static void InitializeSynchronously()
    {
        if (_initialized) return;
        _initialized = true;
        var (name, code) = ResolveInitialLanguage();
        LanguageName = name;
        LanguageCode = code;
        LoadBundledStrings(code);
    }

    private static (string Name, string Code) ResolveInitialLanguage()
    {
        // 1. Fast local cache written whenever language is applied/changed.
        try
        {
            if (File.Exists(LocaleCachePath))
            {
                var raw = File.ReadAllText(LocaleCachePath).Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    var parts = raw.Split('|', 2);
                    if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        return (parts[0].Trim(), parts[1].Trim());
                    }
                    return MapLanguageTag(raw);
                }
            }
        }
        catch { }

        // 2. Check existing backend session.json so upgrades preserve user preference on first boot.
        try
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuroraMusicWindows", "session.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraMusic", "session.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuroraMusic", "session.json"),
            };
            foreach (var path in candidates)
            {
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("language", out var langEl) && langEl.ValueKind == JsonValueKind.String)
                {
                    var saved = langEl.GetString();
                    if (!string.IsNullOrWhiteSpace(saved))
                    {
                        return MapSavedSessionLanguage(saved);
                    }
                }
            }
        }
        catch { }

        // 3. First launch: detect Windows system UI language and map to one of the 19 supported locales.
        try
        {
            var prefs = Windows.System.UserProfile.GlobalizationPreferences.Languages;
            if (prefs is { Count: > 0 })
            {
                foreach (var tag in prefs)
                {
                    var mapped = MapLanguageTag(tag);
                    if (mapped.Code != "en" || tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    {
                        return mapped;
                    }
                }
            }
        }
        catch { }

        return MapLanguageTag(CultureInfo.CurrentUICulture.Name);
    }

    private static (string Name, string Code) MapSavedSessionLanguage(string saved) => saved.Trim() switch
    {
        "中文" or "CHINESE" or "zh-CN" => ("CHINESE", "zh-CN"),
        "繁體中文（台灣）" or "TRADITIONAL_TW" or "zh-TW" => ("TRADITIONAL_TW", "zh-TW"),
        "繁體中文（香港）" or "TRADITIONAL_HK" or "zh-HK" => ("TRADITIONAL_HK", "zh-HK"),
        "English" or "ENGLISH" or "en" => ("ENGLISH", "en"),
        "Deutsch" or "GERMAN" or "de" => ("GERMAN", "de"),
        "Français" or "FRENCH" or "fr" => ("FRENCH", "fr"),
        "Русский" or "RUSSIAN" or "ru" => ("RUSSIAN", "ru"),
        "Español" or "SPANISH" or "es" => ("SPANISH", "es"),
        "Português (Portugal)" or "PORTUGUESE_PT" or "pt-PT" => ("PORTUGUESE_PT", "pt-PT"),
        "Português (Brasil)" or "PORTUGUESE_BR" or "pt-BR" => ("PORTUGUESE_BR", "pt-BR"),
        "日本語" or "JAPANESE" or "ja" => ("JAPANESE", "ja"),
        "한국어" or "KOREAN" or "ko" => ("KOREAN", "ko"),
        "Nederlands" or "DUTCH" or "nl" => ("DUTCH", "nl"),
        "Italiano" or "ITALIAN" or "it" => ("ITALIAN", "it"),
        "Polski" or "POLISH" or "pl" => ("POLISH", "pl"),
        "Українська" or "UKRAINIAN" or "uk" => ("UKRAINIAN", "uk"),
        "Čeština" or "CZECH" or "cs" => ("CZECH", "cs"),
        "Svenska" or "SWEDISH" or "sv" => ("SWEDISH", "sv"),
        "Magyar" or "HUNGARIAN" or "hu" => ("HUNGARIAN", "hu"),
        _ => MapLanguageTag(saved),
    };

    public static (string Name, string Code) MapLanguageTag(string? rawTag)
    {
        var tag = (rawTag ?? "").Trim().Replace('_', '-').ToLowerInvariant();
        if (tag.StartsWith("zh"))
        {
            if (tag.Contains("-hk") || tag.Contains("-mo")) return ("TRADITIONAL_HK", "zh-HK");
            if (tag.Contains("-tw") || tag.Contains("hant")) return ("TRADITIONAL_TW", "zh-TW");
            return ("CHINESE", "zh-CN");
        }
        if (tag.StartsWith("pt"))
        {
            return tag.Contains("-br") ? ("PORTUGUESE_BR", "pt-BR") : ("PORTUGUESE_PT", "pt-PT");
        }
        if (tag.StartsWith("de")) return ("GERMAN", "de");
        if (tag.StartsWith("fr")) return ("FRENCH", "fr");
        if (tag.StartsWith("ru")) return ("RUSSIAN", "ru");
        if (tag.StartsWith("es")) return ("SPANISH", "es");
        if (tag.StartsWith("ja")) return ("JAPANESE", "ja");
        if (tag.StartsWith("ko")) return ("KOREAN", "ko");
        if (tag.StartsWith("nl")) return ("DUTCH", "nl");
        if (tag.StartsWith("it")) return ("ITALIAN", "it");
        if (tag.StartsWith("pl")) return ("POLISH", "pl");
        if (tag.StartsWith("uk")) return ("UKRAINIAN", "uk");
        if (tag.StartsWith("cs")) return ("CZECH", "cs");
        if (tag.StartsWith("sv")) return ("SWEDISH", "sv");
        if (tag.StartsWith("hu")) return ("HUNGARIAN", "hu");
        return ("ENGLISH", "en");
    }

    private static void LoadBundledStrings(string code)
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var paths = new[]
            {
                Path.Combine(baseDir, "i18n", code + ".json"),
                Path.Combine(baseDir, "..", "src", "main", "resources", "i18n", code + ".json"),
            };
            foreach (var path in paths)
            {
                if (!File.Exists(path)) continue;
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (dict is null || dict.Count == 0) continue;
                Strings.Clear();
                foreach (var (k, v) in dict)
                {
                    if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v)) Strings[k] = v;
                }
                return;
            }
        }
        catch { }
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        if (Strings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        if (UiOnly.TryGetValue(key, out var pair)) return IsChinese ? pair.Zh : pair.En;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        var template = Get(key);
        try { return string.Format(template, args); }
        catch (FormatException)
        {
            System.Diagnostics.Debug.WriteLine($"Invalid localized format: {key}");
            try { return string.Format(key, args); }
            catch (FormatException) { return key; }
        }
    }

    private static readonly object LocaleCacheLock = new();

    private static void WriteLocaleCache()
    {
        string? tempPath = null;
        try
        {
            lock (LocaleCacheLock)
            {
                var dir = Path.GetDirectoryName(LocaleCachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                tempPath = LocaleCachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, $"{LanguageName}|{LanguageCode}");
                File.Move(tempPath, LocaleCachePath, overwrite: true);
                tempPath = null;
            }
        }
        catch (Exception ex)
        {
            AuroraWinUI.Core.AppLogger.Diag("LocalizationService.WriteLocaleCache", ex.Message);
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception cleanupEx) { AuroraWinUI.Core.AppLogger.Diag("LocalizationService.WriteLocaleCache.Cleanup", cleanupEx.Message); }
            }
        }
    }

    public static void SwitchImmediate(string languageName, string languageCode)
    {
        var nextName = string.IsNullOrWhiteSpace(languageName) ? "CHINESE" : languageName;
        var nextCode = string.IsNullOrWhiteSpace(languageCode) ? "zh-CN" : languageCode;
        LanguageName = nextName;
        LanguageCode = nextCode;
        LoadBundledStrings(nextCode);
        WriteLocaleCache();
        Revision++;
        Changed?.Invoke();
    }

    public static void Apply(string languageName, string languageCode, IReadOnlyDictionary<string, string> values)
    {
        var nextName = string.IsNullOrWhiteSpace(languageName) ? "CHINESE" : languageName;
        var nextCode = string.IsNullOrWhiteSpace(languageCode) ? "zh-CN" : languageCode;
        var sameLanguage = string.Equals(LanguageName, nextName, StringComparison.Ordinal);

        LanguageName = nextName;
        LanguageCode = nextCode;

        // Keep bundled strings as baseline, then overlay backend values so newly added UI keys never disappear.
        if (!sameLanguage || Strings.Count == 0)
        {
            LoadBundledStrings(nextCode);
        }
        foreach (var (key, value) in values)
        {
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value)) Strings[key] = value;
        }

        WriteLocaleCache();

        Revision++;
        Changed?.Invoke();
    }

    public static string StatusText(FeatureStatus status) => Get(status switch
    {
        FeatureStatus.Verified => "Verified",
        FeatureStatus.BusinessConnected => "Business connected",
        FeatureStatus.UiMigrated => "UI migrated",
        _ => "Not migrated",
    });
}
