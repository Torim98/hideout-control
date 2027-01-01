namespace Hideout.Core;

public sealed record MirrorLink(string Name, string? DownloadUrl, string? Link, string? Hash, string? Document);
public sealed record RuntimeNeed(string DisplayName, string Identifier, string MinimumVersion, string DownloadUrl);
public sealed record SptRelease(string SPTVersion, string ClientVersion, string? RuntimeFolderName, List<RuntimeNeed>? RequiredRuntimes, bool LinuxCompatible, List<MirrorLink> Mirrors)
{
    /// <summary>„5.0“ in der Liste, die genaue Version steht nur im Dateinamen.</summary>
    public string FullVersion => System.Text.RegularExpressions.Regex.Match(Mirrors.FirstOrDefault()?.DownloadUrl ?? "", @"SPT-(\d+\.\d+\.\d+)").Groups[1] is { Success: true } match ? match.Value : SPTVersion;
    public int Build => int.Parse(ClientVersion);
}
public sealed record SptPatch(int SourceClientVersion, int TargetClientVersion, string Document, List<MirrorLink> Mirrors);
public sealed record PatchEntry(string? Path, string Kind, string? Blob, long? Size);
public sealed record PatchDocument(int SourceClientVersion, int TargetClientVersion, List<PatchEntry> Entries);

internal sealed record ReleaseList(List<SptRelease> Releases);
internal sealed record PatchList(List<SptPatch> Patches);

public static class ReleaseService
{
    private static readonly string[] Hosts = ["https://patcher.sp-tushonka.com", "https://mirror.sp-tushonka.com", "https://si.sp-tushonka.com"];
    private static DateTime _offlineUntil;

    public static async Task<List<SptRelease>> Releases(CancellationToken token = default) => (await First<ReleaseList>("release.json", token)).Releases;
    /// <summary>Angebotene Patches und dazu jene aus dem Archiv. Für ältere EFT-Stände nimmt SPT sie irgendwann aus dem Angebot.</summary>
    public static async Task<List<SptPatch>> Patches(CancellationToken token = default)
    {
        var own = ModArchive.Current?.Patches() ?? [];
        try { return [.. (await First<PatchList>("mirrors.json", token, false)).Patches.Concat(own).DistinctBy(patch => (patch.SourceClientVersion, patch.TargetClientVersion))]; }
        catch (HideoutException) when (own.Count > 0) { return own; }
    }

    /// <summary>Nur was die Server gerade anbieten, ohne Rückgriff auf das Archiv.</summary>
    internal static async Task<(List<SptRelease> Releases, List<SptPatch> Patches)> Offer(CancellationToken token) =>
        ((await First<ReleaseList>("release.json", token, false)).Releases, (await First<PatchList>("mirrors.json", token, false)).Patches);

    private static async Task<T> First<T>(string file, CancellationToken token, bool archive = true) where T : class
    {
        Exception? last = null;
        foreach (var host in DateTime.UtcNow < _offlineUntil ? [] : Hosts)
        {
            try { return await Net.GetJson<T>($"{host}/{file}", token); }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested)) { last = ex; }
        }
        if (last is not null) _offlineUntil = DateTime.UtcNow.AddMinutes(2);
        if (archive && ModArchive.Current?.FindPackage(file) is { } saved && CoreJson.Load<T>(saved) is { } known) return known;
        throw new HideoutException("Die SPT-Downloadserver sind nicht erreichbar", last);
    }

    /// <summary>Kürzester Patch-Weg vom installierten zum benötigten Spielstand. Patches gehen immer nur zurück.</summary>
    public static List<SptPatch> Route(IReadOnlyList<SptPatch> patches, int from, int to)
    {
        if (from == to) return [];
        if (from < to) throw new OutdatedGameException($"Dein EFT (Build {from}) ist älter als der benötigte Build {to}. Bitte erst im BSG-Launcher oder in Steam aktualisieren.");
        var cameFrom = new Dictionary<int, SptPatch>();
        var queue = new Queue<int>([from]);
        while (queue.TryDequeue(out var current))
        {
            foreach (var patch in patches.Where(patch => patch.SourceClientVersion == current && patch.TargetClientVersion != from && cameFrom.TryAdd(patch.TargetClientVersion, patch)))
                queue.Enqueue(patch.TargetClientVersion);
            if (!cameFrom.ContainsKey(to)) continue;
            var route = new List<SptPatch>();
            for (var step = to; step != from; step = cameFrom[step].SourceClientVersion) route.Insert(0, cameFrom[step]);
            return route;
        }
        var newest = patches.Count == 0 ? 0 : patches.Max(patch => patch.SourceClientVersion);
        throw newest > from
            ? new OutdatedGameException($"Dein EFT (Build {from}) ist nicht aktuell, Patches starten ab Build {newest}. Bitte erst aktualisieren.")
            : new HideoutException($"Für dein EFT (Build {from}) gibt es noch keinen Patch auf Build {to}. Nach einem EFT-Update dauert das meist bis zu 24 Stunden.");
    }
}
