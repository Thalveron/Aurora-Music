namespace Aurora.WinUI.Services;

/// <summary>
/// Centralized external links and update endpoints for Aurora Music so website,
/// GitHub repository, releases and raw update manifest URLs have a single source of truth.
/// </summary>
public static class AppLinks
{
    public const string Website = "https://aurora.shihao.org";
    public const string WebsiteDisplay = "aurora.shihao.org";
    public const string GitHubRepo = "https://github.com/Thalveron/Aurora-Music";
    public const string GitHubDisplay = "github.com/Thalveron/Aurora-Music";
    public const string Issues = GitHubRepo + "/issues";
    public const string Releases = GitHubRepo + "/releases";
    public const string GhProxyPrefix = "https://gh-proxy.com/";
    public const string UpdateManifestPrimary =
        "https://raw.githubusercontent.com/Thalveron/Aurora-Music/main/updates/windows.json";
    public const string UpdateManifestMirror = GhProxyPrefix + UpdateManifestPrimary;
    public const string License = GitHubRepo + "/blob/main/LICENSE";
    public const string ThirdPartyNotices = GitHubRepo + "/blob/main/docs/DEPENDENCIES.md";
}
