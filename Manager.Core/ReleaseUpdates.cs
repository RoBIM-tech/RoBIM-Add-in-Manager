using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoBIM.Manager.Core;

public sealed record ReleaseOffer(string Version, string Channel, long AssetId = 0, string Digest = "", string Branch = "");

public sealed record ReleaseChannels(ReleaseOffer? Stable, ReleaseOffer? Test, string? StableError = null, string? TestError = null)
{
    public bool HasNewTest(string installedStable = "")
    {
        if (Test is null) return false;
        return (Stable is null || ReleaseUpdates.IsNewer(Stable.Version, "", Test)) &&
            (installedStable.Length == 0 || ReleaseUpdates.IsNewer(installedStable, "", Test));
    }
}

// Metadata only. This service never downloads or prepares an install payload.
public static class ReleaseUpdates
{
    public static ExtensionRepository[] Targets(IEnumerable<ExtensionRepository> repositories, string? host)
    {
        if (host is not (null or "revit" or "autocad")) throw new ArgumentException("지원하지 않는 프로그램입니다.", nameof(host));
        return repositories.GroupBy(r => r.Repository, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First() with { Packages = group.SelectMany(r => r.Packages)
                .Where(p => host == null || p.Host == host).DistinctBy(p => p.Id).ToArray() })
            .Where(r => r.Packages.Length > 0).ToArray();
    }

    public static async Task<JsonDocument> ReleaseList(ExtensionRepository repository,
        Func<string, Task<HttpResponseMessage>>? request = null)
    {
        var route = "/repos/" + repository.Repository + "/releases?per_page=100";
        using var response = await (request == null ? GitHubSession.Request(route) : request(route));
        if (!response.IsSuccessStatusCode) throw new IOException($"배포 릴리스 조회 실패 ({(int)response.StatusCode})");
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (json.RootElement.ValueKind == JsonValueKind.Array) return json;
        json.Dispose();
        throw new IOException("GitHub 릴리스 목록 형식 오류");
    }

    public static async Task<ReleaseOffer> Check(ExtensionRepository repository, ExtensionPackage package)
    {
        if (package.Distribution == "git")
        {
            using var response = await GitHubSession.Request("/repos/" + repository.Repository + "/commits/" + Uri.EscapeDataString(repository.Branch));
            if (!response.IsSuccessStatusCode) throw new IOException("소스 버전을 확인하지 못했습니다.");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var sha = document.RootElement.GetProperty("sha").GetString() ?? "";
            if (!Regex.IsMatch(sha, "^[a-fA-F0-9]{40}$")) throw new IOException("소스 버전 정보 오류");
            return new(repository.Branch + "@" + sha[..12], package.Channel, Branch: repository.Branch);
        }
        using var json = await ReleaseList(repository);
        return Select(json.RootElement, package);
    }
    public static async Task<ReleaseChannels> CheckChannels(ExtensionRepository repository, ExtensionPackage package)
    {
        _ = ExtensionCatalog.ReleaseChannel(package, "stable");
        using var json = await ReleaseList(repository);
        return SelectChannels(json.RootElement, package);
    }
    public static ReleaseChannels SelectChannels(JsonElement releases, ExtensionPackage package)
    {
        ReleaseOffer? stable = null, test = null; string? stableError = null, testError = null;
        try { stable = Find(releases, ExtensionCatalog.ReleaseChannel(package, "stable")); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or FormatException) { stableError = ex.Message; }
        try { test = Find(releases, ExtensionCatalog.ReleaseChannel(package, "test")); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or FormatException) { testError = ex.Message; }
        return new(stable, test, stableError, testError);
    }
    public static ReleaseOffer Select(JsonElement releases, ExtensionPackage package) =>
        Find(releases, package) ?? throw new IOException("배포 구분에 맞는 ZIP을 찾지 못했습니다.");
    private static ReleaseOffer? Find(JsonElement releases, ExtensionPackage package)
    {
        ReleaseOffer? newest = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || (package.Channel is "test" or "stable" && release.GetProperty("prerelease").GetBoolean() != (package.Channel == "test"))) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (package.Id == Catalog.Cad.Id && package.Host == "autocad" ? !CadLoaderAssets.Matches(package.Asset, asset.GetProperty("name").GetString()) : asset.GetProperty("name").GetString() != package.Asset) continue;
                var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
                if (asset.GetProperty("size").GetInt64() is <= 0 or > 128L * 1024 * 1024 || digest is null || !Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$"))
                    throw new IOException("ZIP 크기 또는 SHA-256 배포 검증 정보 오류");
                var candidate = new ReleaseOffer(release.GetProperty("tag_name").GetString()!, package.Channel == "unknown" ? (release.GetProperty("prerelease").GetBoolean() ? "test" : "stable") : package.Channel, asset.GetProperty("id").GetInt64(), digest);
                if (newest is null || IsNewer(newest.Version, newest.Channel, candidate))
                    newest = candidate;
                break;
            }
        }
        return newest;
    }
    public static bool VersionsComparable(string first, string second) => Parse(first) is not null && Parse(second) is not null;
    public static bool IsNewer(string installed, string installedChannel, ReleaseOffer offer)
    {
        if (string.IsNullOrWhiteSpace(installed)) return false; // Unknown is not an uninstalled or outdated version.
        if (installedChannel == "stable" && offer.Channel == "test") return false;
        var oldGit = installed.LastIndexOf('@'); var newGit = offer.Version.LastIndexOf('@');
        if (oldGit > 0 && newGit > 0)
            return installed[..oldGit] == offer.Version[..newGit] && !installed.Equals(offer.Version, StringComparison.OrdinalIgnoreCase);
        var previous = Parse(installed); var next = Parse(offer.Version);
        if (previous is null || next is null) return false;
        for (var i = 0; i < 4; i++)
        {
            var difference = previous.Value.Numbers[i].CompareTo(next.Value.Numbers[i]);
            if (difference != 0) return difference < 0;
        }
        var a = previous.Value.Pre; var b = next.Value.Pre;
        if (a == b) return false;
        if (a.Length == 0) return false;
        if (b.Length == 0) return true;
        var aa = a.Split('.'); var bb = b.Split('.');
        for (var i = 0; i < Math.Min(aa.Length, bb.Length); i++)
        {
            var difference = CompareIdentifier(aa[i], bb[i]);
            if (difference != 0) return difference < 0;
        }
        return aa.Length < bb.Length;
    }
    private static int CompareIdentifier(string a, string b)
    {
        var an = BigInteger.TryParse(a, out var av); var bn = BigInteger.TryParse(b, out var bv);
        if (an && bn) return av.CompareTo(bv);
        if (an != bn) return an ? -1 : 1;
        var chunksA = Regex.Matches(a, @"\d+|\D+");
        var chunksB = Regex.Matches(b, @"\d+|\D+");
        for (var i = 0; i < Math.Min(chunksA.Count, chunksB.Count); i++)
        {
            var ca = chunksA[i].Value; var cb = chunksB[i].Value;
            var can = BigInteger.TryParse(ca, out var cav); var cbn = BigInteger.TryParse(cb, out var cbv);
            var diff = can && cbn ? cav.CompareTo(cbv) : string.Compare(ca, cb, StringComparison.OrdinalIgnoreCase);
            if (diff != 0) return diff;
        }
        return chunksA.Count.CompareTo(chunksB.Count);
    }
    private static (BigInteger[] Numbers, string Pre)? Parse(string text)
    {
        var match = Regex.Match(text, @"^[vV]?(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$");
        if (!match.Success || text.Length > 200) return null;
        return (Enumerable.Range(1, 4).Select(i => match.Groups[i].Success ? BigInteger.Parse(match.Groups[i].Value) : BigInteger.Zero).ToArray(), match.Groups[5].Value);
    }
}
