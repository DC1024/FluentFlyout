using FluentFlyoutWPF.Classes.Utils;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Windows.ApplicationModel;

namespace FluentFlyoutWPF.Classes.Services;

public sealed record PortableRelease(string Tag, string Title, string Notes, DateTimeOffset Published)
{
    private const string Repository = "https://github.com/DC1024/FluentFlyout";
    public const string ChangelogUrl = Repository + "/blob/master/CHANGELOG.md";
    public const string ReleasesUrl = Repository + "/releases";
    public string Url => ReleasesUrl + "/tag/" + Uri.EscapeDataString(Tag);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static string CurrentVersion
    {
        get
        {
            if (StartupRegistration.IsPackaged)
            {
                var package = Package.Current.Id.Version;
                var versionText = $"v{package.Major}.{package.Minor}.{package.Build}";
                return package.Revision == 0 ? versionText : $"{versionText}.{package.Revision}";
            }
            var version = typeof(App).Assembly.GetName().Version!;
            return "v" + version.ToString(version.Revision > 0 ? 4 : 3);
        }
    }

    public static Version ParseVersion(string tag)
    {
        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        var parsed = Version.Parse(text);
        return new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));
    }

    internal static async Task<PortableRelease?> LatestAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/DC1024/FluentFlyout/releases/latest");
        request.Headers.UserAgent.ParseAdd("FluentFlyoutLyrics/" + CurrentVersion.TrimStart('v'));
        using var response = await Client.SendAsync(request, cancellationToken);
        return await ReadResponseAsync(response, cancellationToken);
    }

    internal static async Task<PortableRelease?> ReadResponseAsync(HttpResponseMessage response,
        CancellationToken cancellationToken = default)
    {
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var release = document.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
        _ = ParseVersion(tag);
        return new PortableRelease(tag, release.GetProperty("name").GetString() ?? tag,
            release.GetProperty("body").GetString() ?? string.Empty, release.GetProperty("published_at").GetDateTimeOffset());
    }
}