using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hideout.Core;

public sealed record ForgeOwner(string? Name);
public sealed record ForgeVersion(int Id, string Version, string Link, [property: JsonPropertyName("spt_version_constraint")] string? SptConstraint,
    [property: JsonPropertyName("content_length")] long? Size, [property: JsonPropertyName("fika_compatibility")] string? Fika,
    [property: JsonPropertyName("published_at")] DateTimeOffset? Published, [property: JsonPropertyName("updated_at")] DateTimeOffset? Updated = null);
public sealed record ForgeMod(int Id, string Name, string? Guid, string? Teaser, long? Downloads, [property: JsonPropertyName("detail_url")] string? DetailUrl,
    ForgeOwner? Owner, List<ForgeVersion>? Versions)
{
    public ForgeVersion? Latest => Versions?.FirstOrDefault();
}
public sealed record ForgePage<T>(bool Success, List<T> Data);
internal sealed record ForgeEntry<T>(T Data);
public sealed record ForgeDependency(int Id, string Name, [property: JsonPropertyName("latest_compatible_version")] ForgeVersion? Latest, bool Conflict, List<ForgeDependency>? Dependencies);
internal sealed record ForgeDependencies(JsonElement Data);
public sealed record ForgeAddonVersion(int Id, string Version, string Link, [property: JsonPropertyName("content_length")] long? Size, [property: JsonPropertyName("mod_version_constraint")] string? ModConstraint,
    [property: JsonPropertyName("updated_at")] DateTimeOffset? Updated = null);
/// <summary>Zusatz zu einer Mod. Die Mod-Seite führt Addons getrennt und nennt sie nicht als Abhängigkeit.</summary>
public sealed record ForgeAddon(int Id, string Name, string? Slug, string? Teaser, [property: JsonPropertyName("detail_url")] string? DetailUrl, [property: JsonPropertyName("mod_id")] int? ModId,
    [property: JsonPropertyName("is_detached")] bool Detached, List<ForgeAddonVersion>? Versions)
{
    /// <summary>Neueste Addon-Version, die zu dieser Mod-Version passt.</summary>
    public ForgeAddonVersion? Best(string modVersion) => Versions?.Where(version => VersionRange.Matches(modVersion, version.ModConstraint)).MaxBy(version => VersionRange.Parse(version.Version));
    public bool ForFika => ModId is { } id && !SptVersions.FikaMods.Contains(id) && $"{Name} {Slug} {Teaser}".Contains("fika", StringComparison.OrdinalIgnoreCase);
}
public sealed record ForgeUpdate([property: JsonPropertyName("current_version")] ForgeUpdateCurrent Current, [property: JsonPropertyName("recommended_version")] ForgeVersion Recommended)
{
    /// <summary>Gleiche Version, aber der Autor hat die Datei ausgetauscht.</summary>
    public bool Hotfix { get; init; }
}
public sealed record ForgeUpdateCurrent([property: JsonPropertyName("mod_id")] int ModId, string Name, string Version);
internal sealed record ForgeUpdates(ForgeUpdateData Data);
internal sealed record ForgeUpdateData(List<ForgeUpdate>? Updates, [property: JsonPropertyName("up_to_date")] List<ForgeUpdateCurrent>? UpToDate,
    [property: JsonPropertyName("incompatible_with_spt")] List<ForgeUpdateCurrent>? Incompatible = null);
/// <summary>Was hinter einem Download-Link gerade wirklich liegt.</summary>
internal sealed record RemoteFile(long? Size, DateTimeOffset? Modified);

/// <summary>Öffentliche Lese-API der Mod-Seite sp-mod.com.</summary>
public static class Forge
{
    private const string Base = "https://sp-mod.com/api/v0";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Time, object Value)> Cache = new();

    /// <summary>Die Mod-Seite begrenzt Anfragen je Minute. Beim Hin- und Herklicken reicht der Stand von eben.</summary>
    private static async Task<T> Get<T>(string url, CancellationToken token) where T : class
    {
        if (Cache.TryGetValue(url, out var hit) && DateTime.UtcNow - hit.Time < TimeSpan.FromMinutes(5)) return (T)hit.Value;
        var value = await Net.GetJson<T>(url, token);
        Cache[url] = (DateTime.UtcNow, value);
        return value;
    }

    private static DateTime _offlineUntil;
    private static RateLimitException? _limit;
    /// <summary>Die Mod-Seite antwortet nicht oder bremst, Angaben kommen aus dem Archiv.</summary>
    public static bool IsOffline => DateTime.UtcNow < _offlineUntil;
    public static string? Notice => !IsOffline ? null : (_limit?.Message ?? "Die Mod-Seite ist nicht erreichbar") + ". Bis dahin arbeitet Hideout Control mit deinem Archiv.";

    private static readonly AsyncLocal<bool> Only = new();
    /// <summary>Dieser Ablauf soll bewusst nur das Archiv nutzen, auch wenn die Mod-Seite erreichbar ist.</summary>
    internal static bool OnlyArchive => Only.Value;
    internal static async Task<T> FromArchive<T>(Func<Task<T>> action)
    {
        Only.Value = true;
        try { return await action(); } finally { Only.Value = false; }
    }

    /// <summary>Fragt die Mod-Seite und sonst das eigene Archiv. Ohne Archiv bleibt der Fehler, wie er ist.</summary>
    internal static async Task<T> Ask<T>(Func<Task<T>> online, Func<ModArchive, T> archive, CancellationToken token)
    {
        var own = ModArchive.Current is { HasCatalog: true } current ? current : null;
        if (own is not null && (IsOffline || OnlyArchive)) return archive(own);
        try { return await online(); }
        catch (Exception ex) when (own is not null && ex is HttpRequestException or JsonException or RateLimitException || (own is not null && ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            // Ein einzelnes 404 heißt nur, dass es diese Mod nicht mehr gibt
            if (ex is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }) (_limit, _offlineUntil) = (ex as RateLimitException, DateTime.UtcNow + (ex is RateLimitException limit ? limit.Wait : TimeSpan.FromMinutes(2)));
            return archive(own!);
        }
    }

    private static string Q(string text) => Uri.EscapeDataString(text);

    public static Task<List<ForgeMod>> Search(string text, string? spt, CancellationToken token = default) => Ask(async () =>
    {
        var filter = spt is null ? "" : $"&{Q("filter[spt_version]")}={Q(spt)}";
        var query = string.IsNullOrWhiteSpace(text) ? "&sort=-downloads" : $"&query={Q(text)}";
        var found = (await Get<ForgePage<ForgeMod>>($"{Base}/mods?per_page=30&include=versions{filter}{query}", token)).Data;
        if (spt is null || string.IsNullOrWhiteSpace(text)) return found;
        var all = (await Get<ForgePage<ForgeMod>>($"{Base}/mods?per_page=30&include=versions{query}", token)).Data;
        return [.. found, .. all.Where(mod => ModArchive.Fit(mod, spt) is not null && !found.Exists(known => known.Id == mod.Id))];
    }, archive => archive.Search(text, spt), token);

    /// <summary>Alle Mods für eine SPT-Version, die beliebtesten zuerst.</summary>
    public static async Task<List<ForgeMod>> Popular(string spt, CancellationToken token = default)
    {
        const int size = 50;
        var result = new List<ForgeMod>();
        for (var page = 1; ; page++)
        {
            var found = (await Net.GetJson<ForgePage<ForgeMod>>($"{Base}/mods?per_page={size}&page={page}&sort=-downloads&include=versions&{Q("filter[spt_version]")}={Q(spt)}", token)).Data;
            result.AddRange(found);
            // Verschiebt sich die Reihenfolge während des Ladens, käme eine Mod doppelt
            if (found.Count < size) return result.DistinctBy(mod => mod.Id).ToList();
        }
    }

    /// <summary>Mods nach ID. Mit <paramref name="spt"/> nur jene, die es für diese Version gibt.</summary>
    public static Task<List<ForgeMod>> ByIds(IEnumerable<int> ids, string? spt, CancellationToken token = default) => Ask(async () =>
    {
        var result = new List<ForgeMod>();
        foreach (var chunk in ids.Distinct().Chunk(40))
        {
            var filter = spt is null ? "" : $"&{Q("filter[spt_version]")}={Q(spt)}";
            result.AddRange((await Get<ForgePage<ForgeMod>>($"{Base}/mods?per_page=50&include=versions&{Q("filter[id]")}={string.Join(',', chunk)}{filter}", token)).Data);
        }
        if (spt is not null) result.AddRange(await Inexact(ids.Except(result.Select(mod => mod.Id)), spt, token));
        // Ausgeblendete Mods wie Fikas Server-Teil fehlen in der Liste. Was wir davon haben, steht im Archiv, sonst gibt es wenigstens die Seite selbst
        int[] Missing() => [.. ids.Distinct().Except(result.Select(mod => mod.Id))];
        if (Missing() is { Length: > 0 } hidden && ModArchive.Current is { HasCatalog: true } own) result.AddRange(own.ByIds(hidden, spt));
        if (spt is null) foreach (var id in Missing()) if (await Single(id, token) is { } mod) result.Add(mod);
        return result;
    }, archive => archive.ByIds(ids, spt), token);

    /// <summary>Manche Autoren tragen nur „5“ ein. Der Versionsfilter der Mod-Seite übergeht solche Mods, deshalb ohne ihn fragen und selbst prüfen.</summary>
    private static async Task<List<ForgeMod>> Inexact(IEnumerable<int> ids, string spt, CancellationToken token)
    {
        var result = new List<ForgeMod>();
        foreach (var chunk in ids.Distinct().Chunk(40))
            result.AddRange((await Get<ForgePage<ForgeMod>>($"{Base}/mods?per_page=50&include=versions&{Q("filter[id]")}={string.Join(',', chunk)}", token)).Data.Where(mod => ModArchive.Fit(mod, spt) is not null));
        return result;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> Gone = new();
    private static async Task<ForgeMod?> Single(int id, CancellationToken token)
    {
        if (Gone.TryGetValue(id, out var seen) && DateTime.UtcNow - seen < TimeSpan.FromMinutes(30)) return null;
        try { return (await Get<ForgeEntry<ForgeMod>>($"{Base}/mod/{id}", token)).Data; }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { Gone[id] = DateTime.UtcNow; return null; }
    }

    /// <summary>Adressen der Mod-Seiten.</summary>
    public static async Task<Dictionary<int, string?>> Pages(IReadOnlyCollection<int> ids, CancellationToken token = default) =>
        (await ByIds(ids, null, token)).DistinctBy(mod => mod.Id).ToDictionary(mod => mod.Id, mod => mod.DetailUrl);

    public static Task<ForgeVersion?> BestVersion(int modId, string spt, CancellationToken token = default) => Ask(async () =>
        (await Get<ForgePage<ForgeVersion>>($"{Base}/mod/{modId}/versions?per_page=1&sort=-version&{Q("filter[spt_version]")}={Q(spt)}", token)).Data.FirstOrDefault()
        ?? (await Inexact([modId], spt, token)).Select(mod => ModArchive.Fit(mod, spt)).FirstOrDefault(), archive => archive.Best(modId, spt), token);

    /// <summary>Alle Abhängigkeiten je Mod, auch mittelbare. Gemeinsam abgefragt, damit die Mod-Seite Konflikte untereinander erkennt.</summary>
    public static Task<Dictionary<int, List<ForgeDependency>>> Dependencies(IEnumerable<(int Id, string Version)> mods, string spt, CancellationToken token = default) => Ask(async () =>
    {
        var result = new Dictionary<int, List<ForgeDependency>>();
        foreach (var chunk in mods.Chunk(40))
        {
            var list = string.Join(',', chunk.Select(mod => $"{mod.Id}:{Q(mod.Version)}"));
            foreach (var (id, needs) in ReadDependencies((await Get<ForgeDependencies>($"{Base}/mods/dependencies?mods={list}&spt_version={Q(spt)}", token)).Data)) result[id] = needs;
        }
        return result;
    }, archive => archive.Dependencies(mods.Select(mod => mod.Id), spt), token);

    internal static Dictionary<int, List<ForgeDependency>> ReadDependencies(JsonElement data)
    {
        var result = new Dictionary<int, List<ForgeDependency>>();
        if (data.ValueKind != JsonValueKind.Object) return result;
        foreach (var property in data.EnumerateObject())
            if (int.TryParse(property.Name.Split(':')[0], out var id)) result[id] = Flatten(property.Value.Deserialize<List<ForgeDependency>>(CoreJson.Options));
        return result;
    }

    private static List<ForgeDependency> Flatten(List<ForgeDependency>? direct)
    {
        var flat = new Dictionary<int, ForgeDependency>();
        void Add(IEnumerable<ForgeDependency>? items)
        {
            foreach (var item in items ?? []) if (flat.TryAdd(item.Id, item)) Add(item.Dependencies);
        }
        Add(direct);
        return [.. flat.Values];
    }

    public static Task<List<ForgeAddon>> AddonsOf(IEnumerable<int> mods, CancellationToken token = default) => Addons("mod_id", mods, token);
    public static async Task<ForgeAddon?> Addon(int id, CancellationToken token = default) => (await Addons("id", [id], token)).FirstOrDefault();

    private static Task<List<ForgeAddon>> Addons(string filter, IEnumerable<int> ids, CancellationToken token) => Ask(async () =>
    {
        const int size = 50;
        var result = new List<ForgeAddon>();
        foreach (var chunk in ids.Distinct().Chunk(40))
            for (var page = 1; ; page++)
            {
                var found = (await Get<ForgePage<ForgeAddon>>($"{Base}/addons?per_page={size}&page={page}&include=versions&{Q($"filter[{filter}]")}={string.Join(',', chunk)}", token)).Data;
                result.AddRange(found);
                if (found.Count < size) break;
            }
        return result;
    }, archive => archive.Addons(filter == "id", ids), token);

    /// <summary>Neuere Versionen und die Mods, die laut Mod-Seite aktuell sind.</summary>
    internal static Task<(List<ForgeUpdate> Updates, List<ForgeUpdateCurrent> Current)> Updates(IEnumerable<(int Id, string Version)> mods, string spt, CancellationToken token = default) => Ask(async () =>
    {
        var (updates, current) = (new List<ForgeUpdate>(), new List<ForgeUpdateCurrent>());
        foreach (var chunk in mods.Chunk(40))
        {
            var list = string.Join(',', chunk.Select(mod => $"{mod.Id}:{Q(mod.Version)}"));
            var data = (await Get<ForgeUpdates>($"{Base}/mods/updates?mods={list}&spt_version={Q(spt)}", token)).Data;
            updates.AddRange(data.Updates ?? []);
            current.AddRange(data.UpToDate ?? []);
            foreach (var mod in data.Incompatible ?? [])
                if ((await Inexact([mod.ModId], spt, token)).Select(known => ModArchive.Fit(known, spt)).FirstOrDefault() is { } best)
                    if (GitHubMods.Compare(best.Version, mod.Version) > 0) updates.Add(new ForgeUpdate(mod, best)); else current.Add(mod);
        }
        return (updates, current);
    }, archive => (archive.Updates(mods, spt), new List<ForgeUpdateCurrent>()), token);

    /// <summary>Fragt nur die Kopfdaten ab. Null, wenn der Anbieter keine brauchbaren liefert.</summary>
    internal static async Task<RemoteFile?> Probe(string link, DateTimeOffset? updated, CancellationToken token)
    {
        var key = $"{link}|{updated:O}";
        if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.Time < TimeSpan.FromMinutes(30)) return (RemoteFile)hit.Value;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            Net.ThrowIfLimited(link);
            using var request = new HttpRequestMessage(HttpMethod.Head, link);
            using var response = await Net.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType == "text/html") return null;
            var file = new RemoteFile(response.Content.Headers.ContentLength, response.Content.Headers.LastModified);
            Cache[key] = (DateTime.UtcNow, file);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or RateLimitException || (ex is OperationCanceledException && !token.IsCancellationRequested)) { return null; }
    }
}

public sealed record CatalogAlternative(int ForgeId, string Name, string? Note);
public sealed record CatalogMod(string Name, int? ForgeId, string? Old, bool Required, bool Optional, string? Obsolete, List<CatalogAlternative> Alternatives, string? Hint = null);

/// <summary>Eigene Änderungen an der mitgelieferten Liste. Getrennt gespeichert, damit neue Versionen der Liste trotzdem ankommen.</summary>
public sealed record CatalogChanges
{
    public List<string> Hidden { get; init; } = [];
    public List<CatalogMod> Added { get; init; } = [];
    public Dictionary<string, bool> Optional { get; init; } = [];

    private static string FilePath => Path.Combine(AppPaths.Root, "mod-ampel.json");
    public static CatalogChanges Load() { try { return CoreJson.Load<CatalogChanges>(FilePath) ?? new(); } catch (JsonException) { return new(); } }
    public void Save() => CoreJson.Save(FilePath, this);
    public bool IsEmpty => Hidden.Count == 0 && Added.Count == 0 && Optional.Count == 0;

    public List<CatalogMod> Apply(IEnumerable<CatalogMod> catalog)
    {
        var list = catalog.Where(mod => mod.Required || !Hidden.Contains(mod.Name)).ToList();
        list.AddRange(Added.Where(mod => !list.Any(known => known.ForgeId is not null && known.ForgeId == mod.ForgeId)));
        return list.Select(mod => !mod.Required && Optional.TryGetValue(mod.Name, out var optional) ? mod with { Optional = optional } : mod).ToList();
    }

    public CatalogChanges Add(ForgeMod mod) => this with
    {
        Hidden = Hidden.Where(name => name != mod.Name && ReadinessService.Catalog().Find(known => known.Name == name)?.ForgeId != mod.Id).ToList(),
        Added = [.. Added.Where(known => known.ForgeId != mod.Id), new CatalogMod(mod.Name, mod.Id, null, false, false, null, [])],
    };

    public CatalogChanges Remove(CatalogMod mod) => Added.Exists(known => known.Name == mod.Name && known.ForgeId == mod.ForgeId)
        ? this with { Added = Added.Where(known => known.ForgeId != mod.ForgeId || known.Name != mod.Name).ToList(), Hidden = ReadinessService.Catalog().Exists(known => known.ForgeId == mod.ForgeId) ? [.. Hidden, .. ReadinessService.Catalog().Where(known => known.ForgeId == mod.ForgeId).Select(known => known.Name)] : Hidden }
        : this with { Hidden = [.. Hidden.Where(name => name != mod.Name), mod.Name] };
}

public enum ReadyState { Ready, Alternative, Missing, Obsolete }

public sealed record ReadinessItem(CatalogMod Mod, ReadyState State, int? InstallId, string? InstallName, string? Version, string Detail, string? Url = null);
public sealed record Readiness(string Spt, List<ReadinessItem> Items)
{
    private IEnumerable<ReadinessItem> Counted => Items.Where(item => item.State != ReadyState.Obsolete && !item.Mod.Optional);
    public int Total => Counted.Count();
    public int Ready => Counted.Count(item => item.State == ReadyState.Ready);
    public int Alternative => Counted.Count(item => item.State == ReadyState.Alternative);
    public double Percent => Total == 0 ? 100 : (Ready + Alternative) * 100.0 / Total;
    public bool Playable => Items.Where(item => item.Mod.Required).All(item => item.State != ReadyState.Missing);
    public string Verdict => !Playable ? "Noch nicht spielbar: Fika fehlt"
        : Percent >= 99 ? "Eure Liste ist komplett verfügbar"
        : Percent >= 70 ? "Gut spielbar, einzelne Mods fehlen noch"
        : "Spielbar, aber von eurer Liste fehlt noch viel";
}

public static class ReadinessService
{
    public static List<CatalogMod> Catalog()
    {
        using var stream = typeof(ReadinessService).Assembly.GetManifestResourceStream("catalog.json")!;
        return JsonSerializer.Deserialize<List<CatalogMod>>(stream, CoreJson.Options)!;
    }

    /// <param name="installed">Was für diese Version schon läuft, ist auch ohne Angebot der Mod-Seite bereit.</param>
    public static async Task<Readiness> Check(string spt, IEnumerable<int>? installed = null, CancellationToken token = default)
    {
        var catalog = CatalogChanges.Load().Apply(Catalog());
        var ids = catalog.Where(mod => mod.Obsolete is null).SelectMany(mod => mod.Alternatives.Select(a => a.ForgeId).Concat(mod.ForgeId is { } id ? [id] : [])).ToList();
        var all = Forge.ByIds(ids, null, token);
        var compatible = Forge.ByIds(ids, spt, token);
        var previews = ids.Select(id => ModArchive.Current?.Preview(id, spt)).OfType<ModPreview>().ToList();
        return Evaluate(spt, catalog, GitHubMods.Merge(await all, previews, spt), (await compatible).Select(mod => mod.Id).Concat(previews.Select(preview => preview.Id)).Concat(installed ?? []).ToHashSet());
    }

    internal static Readiness Evaluate(string spt, List<CatalogMod> catalog, List<ForgeMod> known, HashSet<int> compatible)
    {
        var byId = known.DistinctBy(mod => mod.Id).ToDictionary(mod => mod.Id);
        string Last(int id) => byId.TryGetValue(id, out var mod) && mod.Latest is { } latest ? $"zuletzt für SPT {latest.SptConstraint?.TrimStart('~', '^')}" : "auf der Mod-Seite nicht mehr zu finden";
        return new Readiness(spt, catalog.Select(mod =>
        {
            if (mod.Obsolete is { } reason) return new ReadinessItem(mod, ReadyState.Obsolete, null, null, null, reason);
            if (mod.ForgeId is { } id && compatible.Contains(id)) return new ReadinessItem(mod, ReadyState.Ready, id, mod.Name, byId.GetValueOrDefault(id)?.Latest?.Version, byId.GetValueOrDefault(id)?.Latest is { Id: 0 } early ? $"Vorabversion {early.Version} von GitHub" : "verfügbar");
            var alternative = mod.Alternatives.Find(a => compatible.Contains(a.ForgeId));
            if (alternative is not null) return new ReadinessItem(mod, ReadyState.Alternative, alternative.ForgeId, alternative.Name, null, $"Ersatz: {alternative.Name}{(alternative.Note is null ? "" : $" ({alternative.Note})")}");
            var detail = mod.ForgeId is { } own ? Last(own) : "kein Eintrag";
            if (mod.Alternatives.FirstOrDefault() is { } hope) detail += $" · Ersatz {hope.Name}: {Last(hope.ForgeId)}";
            return new ReadinessItem(mod, ReadyState.Missing, null, null, null, detail);
        }).Select(item => item with { Url = (item.InstallId ?? item.Mod.ForgeId) is { } shown ? byId.GetValueOrDefault(shown)?.DetailUrl : null }).ToList());
    }
}
