using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Hideout.Core;

/// <summary>Fassung einer Mod, die es nur auf GitHub gibt. Trägt die Nummer 0, daran ist sie in Listen zu erkennen.</summary>
public sealed record ModPreview(int Id, string Name, ForgeVersion Version, List<int> Needs, string Page);
internal sealed record PreviewList(DateTimeOffset Loaded, List<ModPreview> Mods);

internal sealed record GitHubModFile(string Name, [property: JsonPropertyName("browser_download_url")] string Url, long Size);
internal sealed record GitHubModRelease([property: JsonPropertyName("tag_name")] string Tag, bool Draft, [property: JsonPropertyName("published_at")] DateTimeOffset? Published, [property: JsonPropertyName("html_url")] string Page, List<GitHubModFile> Assets);

/// <param name="Asset">Muster für die passende Datei. Die Gruppe „v“ enthält die Version, sonst gilt der Name des Releases.</param>
internal sealed record GitHubSource(int Id, string Name, string Repo, string Asset, string Tag = "", params int[] Needs);

/// <summary>Vorabversionen für SPT 5.0, die ihre Autoren bisher nur auf GitHub anbieten.</summary>
internal static class GitHubMods
{
    public const string Line = "5.0";
    private const int BigBrain = 902, PathingFixes = 3896;
    internal static string NameOf(int id) => id switch { BigBrain => "BigBrain", PathingFixes => "Pathing Fixes", _ => $"Mod {id}" };
    internal static readonly GitHubSource[] Sources =
    [
        new(791, "SAIN", "Chazut/SAIN", @"^SAIN\.(?<v>\d.*)-SPT-5\.0\.zip$", Needs: [BigBrain]),
        new(2706, "ORBIT", "Chazut/ORBIT", @"^ORBIT-(?<v>\d.*)-SPT-5\.0\.zip$", Needs: [BigBrain, PathingFixes]),
        new(2097, "ABPS - Acid's Bot Placement System", "acidphantasm/botplacementsystem-csharp", @"\.(zip|7z)$", @"^v?3\."),
        new(2430, "ODT's Item Info", "thuynguyentrungdang/ODT-ItemInfo-4.0", @"-5\.0_(?<v>\d.*)\.(zip|7z)$"),
    ];

    /// <summary>Neueste passende Datei je Mod. Quellen, die gerade nicht antworten, behalten ihren alten Stand.</summary>
    public static async Task<List<ModPreview>> Load(IReadOnlyList<ModPreview> known, CancellationToken token)
    {
        var result = new List<ModPreview>();
        foreach (var source in Sources)
            try
            {
                if (Pick(source, await Net.GetJson<List<GitHubModRelease>>($"https://api.github.com/repos/{source.Repo}/releases?per_page=15", token)) is { } found) result.Add(found);
            }
            catch (Exception ex) when (ex is HttpRequestException or HideoutException or JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested))
            { if (known.FirstOrDefault(old => old.Id == source.Id) is { } old) result.Add(old); }
        return result;
    }

    internal static ModPreview? Pick(GitHubSource source, List<GitHubModRelease> releases)
    {
        foreach (var release in releases.Where(release => !release.Draft && Regex.IsMatch(release.Tag, source.Tag)).OrderByDescending(release => release.Published))
        {
            // Hotfixes liegen oft als weitere Datei im selben Release
            var fits = release.Assets.Select(asset => (Asset: asset, Match: Regex.Match(asset.Name, source.Asset))).Where(entry => entry.Match.Success)
                .Select(entry => (entry.Asset, Version: entry.Match.Groups["v"] is { Success: true } named ? named.Value : release.Tag.TrimStart('v', 'V'))).ToList();
            if (fits.Count == 0) continue;
            var (file, version) = fits.OrderByDescending(entry => entry.Version, Comparer<string>.Create(Compare)).First();
            return new ModPreview(source.Id, source.Name, new ForgeVersion(0, version, file.Url, "~5.0.0", file.Size, null, release.Published), [.. source.Needs], release.Page);
        }
        return null;
    }

    /// <summary>Nimmt Vorabversionen in die Liste auf, soweit die Mod-Seite für diese SPT-Version noch nichts hat.</summary>
    internal static List<ForgeMod> Merge(IReadOnlyList<ForgeMod> mods, IReadOnlyList<ModPreview> previews, string spt, IReadOnlyList<ForgeMod>? details = null)
    {
        var result = mods.ToList();
        if (!spt.StartsWith(Line + ".")) return result;
        foreach (var preview in previews)
        {
            var index = result.FindIndex(mod => mod.Id == preview.Id);
            var mod = index >= 0 ? result[index] : details?.FirstOrDefault(known => known.Id == preview.Id);
            if (mod is null || Superseded(mod, preview, spt)) continue;
            var joined = mod with { Versions = [preview.Version, .. mod.Versions ?? []] };
            if (index >= 0) result[index] = joined;
            else if (result.FindIndex(other => (other.Downloads ?? 0) < (mod.Downloads ?? 0)) is >= 0 and var place) result.Insert(place, joined);
            else result.Add(joined);
        }
        return result;
    }

    private static bool Superseded(ForgeMod mod, ModPreview preview, string spt) => Choose(ModArchive.Fit(mod, spt), preview) != preview.Version;

    public static bool Watches(int id) => Sources.Any(source => source.Id == id);

    /// <summary>GitHub gilt nur, solange es die Mod auf der Mod-Seite nicht für diese SPT-Version gibt. Danach kommen auch keine Vorabversionen mehr.</summary>
    public static ForgeVersion? Choose(ForgeVersion? official, ModPreview? preview) => official ?? preview?.Version;

    /// <summary>Update für eine installierte Fassung, null ohne neuere. Der Wechsel von GitHub zur Mod-Seite stuft nie zurück.</summary>
    public static ForgeVersion? Next(string installed, ForgeVersion? official, ModPreview? preview) =>
        Choose(official, preview) is { } best && Compare(best.Version, installed) > 0 ? best : null;

    /// <summary>Die neuere von beiden, bei Gleichstand die erste.</summary>
    internal static ForgeVersion? Newer(ForgeVersion? first, ForgeVersion? second) =>
        first is null || (second is not null && Compare(second.Version, first.Version) > 0) ? second : first;

    /// <summary>Vergleicht auch Vorabversionen: rc5 vor rc5.2 vor rc10 vor der fertigen Version.</summary>
    internal static int Compare(string a, string b)
    {
        if (VersionRange.Parse(a).CompareTo(VersionRange.Parse(b)) is not 0 and var order) return order;
        var (left, right) = (Suffix(a), Suffix(b));
        return left.Length == 0 || right.Length == 0 ? right.Length.CompareTo(left.Length) : string.CompareOrdinal(Sortable(left), Sortable(right));
        static string Suffix(string version) => version.Split('+')[0] is var text && text.IndexOf('-') is >= 0 and var dash ? text[(dash + 1)..] : "";
    }
    private static string Sortable(string version) => Regex.Replace(version.ToLowerInvariant(), @"\d+", number => number.Value.PadLeft(6, '0'));
}
