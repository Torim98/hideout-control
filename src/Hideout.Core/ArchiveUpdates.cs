using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Core;

/// <summary>Etwas im Archiv ist veraltet. <paramref name="Load"/> holt die neue Fassung.</summary>
public sealed record ArchiveUpdate(string Kind, string Name, string Reason, Func<IProgress<StepProgress>, CancellationToken, Task> Load);
public sealed record ArchiveCheck(List<ArchiveUpdate> Updates, List<string> Problems);

internal sealed record NuGetVersions(List<string> Versions);

/// <summary>Vergleicht das Archiv mit dem, was die SPT-Seiten, GitHub und der NuGet-Server gerade anbieten.</summary>
public static class ArchiveUpdates
{
    private const string NuGet = "https://nuget.sp-tushonka.com/v3/package";

    public static async Task<ArchiveCheck> Check(ModArchive archive, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var checks = new (string Kind, Func<Task<List<ArchiveUpdate>>> Run)[] { ("SPT-Pakete", () => Packages(archive, token)), ("Mods", () => Mods(archive, progress, token)), ("NuGet-Pakete", () => NuGetPackages(archive, token)), ("Quellcode", () => Sources(archive, progress, token)) };
        // Verschiedene Quellen, also gleichzeitig. Fällt eine aus, zählen die anderen trotzdem
        var results = await Task.WhenAll(checks.Select(async check =>
        {
            try { return (Updates: await Task.Run(check.Run, token), Problem: (string?)null); }
            catch (Exception ex) when (ex is HttpRequestException or HideoutException or JsonException or IOException or System.ComponentModel.Win32Exception || (ex is OperationCanceledException && !token.IsCancellationRequested)) { return (Updates: [], Problem: $"{check.Kind}: {ex.Message}"); }
        }));
        return new ArchiveCheck([.. results.SelectMany(result => result.Updates)], [.. results.Select(result => result.Problem).OfType<string>()]);
    }

    private static async Task<List<ArchiveUpdate>> Packages(ModArchive archive, CancellationToken token)
    {
        var result = new List<ArchiveUpdate>();
        var (releases, patches) = await ReleaseService.Offer(token);
        var (chosen, route) = ModArchive.Wanted(releases, patches);
        foreach (var release in chosen)
        {
            var mirror = release.Mirrors.First(link => link.DownloadUrl is not null);
            var file = archive.FindPackage(Path.GetFileName(new Uri(mirror.DownloadUrl!).LocalPath));
            if (file is null) result.Add(new("SPT-Paket", $"SPT {release.FullVersion}", "fehlt noch", archive.AddPackages));
            else if (!await Task.Run(() => Hashes.IsMd5(file, mirror.Hash!), token)) result.Add(new("SPT-Paket", $"SPT {release.FullVersion}", "gleiche Nummer, aber neue Datei", archive.AddPackages));
        }
        var own = archive.Patches();
        foreach (var patch in route.Where(patch => !own.Exists(known => known.SourceClientVersion == patch.SourceClientVersion && known.TargetClientVersion == patch.TargetClientVersion && known.Document.Equals(patch.Document, StringComparison.OrdinalIgnoreCase))))
            result.Add(new("Patch", $"EFT {patch.SourceClientVersion} auf {patch.TargetClientVersion}", "fehlt noch oder wurde ersetzt", archive.AddPackages));
        return result;
    }

    private static async Task<List<ArchiveUpdate>> Mods(ModArchive archive, IProgress<StepProgress> progress, CancellationToken token)
    {
        var result = new List<ArchiveUpdate>();
        var index = archive.Index();
        var ids = index.Select(group => int.TryParse(group.Key, out var id) ? id : 0).Where(id => id > 0).ToList();
        if (ids.Count == 0) return result;
        var versions = await ModArchive.Versions(token);
        foreach (var spt in versions) await archive.Catalog(spt, token: token);
        progress.Report(new StepProgress("Mods prüfen"));
        // Nur nach den archivierten Mods fragen, die ganze Liste wären Dutzende Abfragen
        await archive.RefreshPreviews(true, token);
        var mods = GitHubMods.Merge((await Forge.ByIds(ids, null, token)).DistinctBy(mod => mod.Id).ToList(), archive.Previews(), versions[0]);
        if (Forge.Notice is { } notice) throw new HideoutException(notice);
        // Jede Mod zählt nur für die neueste SPT-Version, die es von ihr gibt
        var targets = mods.Select(mod => (Mod: mod, Spt: versions.Find(spt => ModArchive.Fit(mod, spt) is not null))).Where(entry => entry.Spt is not null).ToList();
        foreach (var group in targets.GroupBy(entry => entry.Spt!))
            await archive.Learn(group.Select(entry => (entry.Mod.Id, Own: ModArchive.Stored(index, entry.Mod, group.Key))).Where(entry => entry.Own is not null).Select(entry => (entry.Id, entry.Own!.Version)).ToList(), group.Key, token);
        foreach (var (mod, target) in targets)
        {
            var (spt, fit) = (target!, ModArchive.Fit(mod, target!)!);
            var own = ModArchive.Stored(index, mod, spt);
            var old = own?.Version != fit.Version;
            if (!old && !await IsReplaced(archive.Locate(mod.Id.ToString(), fit.Version), fit, token)) continue;
            result.Add(new("Mod", mod.Name, own is null ? $"jetzt für SPT {spt} erschienen: {fit.Version}" : old ? $"{own.Version} → {fit.Version} für SPT {spt}" : $"{fit.Version}: Datei wurde ausgetauscht", async (report, stop) =>
            {
                if (await archive.Add([mod], spt, report, stop, replace: !old) is { Failed: { Count: > 0 } failed }) throw new HideoutException("Nicht geladen: " + string.Join(", ", failed));
            }));
        }
        return result;
    }

    /// <summary>Der Zeitstempel der Mod-Seite ist nur der Anlass, die Größe beim Anbieter entscheidet.</summary>
    private static async Task<bool> IsReplaced(string? file, ForgeVersion version, CancellationToken token)
    {
        if (file is null || version.Updated is not { } updated) return false;
        var own = new FileInfo(file);
        if (updated <= own.LastWriteTimeUtc) return false;
        return (await Forge.Probe(version.Link, updated, token))?.Size is { } size && size != own.Length;
    }

    private static async Task<List<ArchiveUpdate>> NuGetPackages(ModArchive archive, CancellationToken token)
    {
        var files = archive.Files("NuGet-Pakete", "*.nupkg").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchiveUpdate>();
        foreach (var id in files.Select(name => Regex.Match(name, @"^(.+?)\.\d+\.\d+").Groups[1].Value.ToLowerInvariant()).Where(id => id.Length > 0).Distinct())
        {
            var versions = (await Net.GetJson<NuGetVersions>($"{NuGet}/{id}/index.json", token)).Versions;
            // Die Liste ist nach Erscheinen sortiert, Vorabversionen nur, wenn es nichts anderes gibt
            var newest = versions.LastOrDefault(version => !version.Contains("-pre.")) ?? versions.LastOrDefault();
            if (newest is null || files.Contains($"{id}.{newest}")) continue;
            result.Add(new("NuGet-Paket", id, $"{newest} fehlt noch", (report, stop) => Net.Download([$"{NuGet}/{id}/{newest}/{id}.{newest}.nupkg"], Path.Combine(archive.Folder("NuGet-Pakete"), $"{id}.{newest}.nupkg"), Archives.IsReadable, report, $"{id} {newest} laden", stop)));
        }
        return result;
    }

    private static async Task<List<ArchiveUpdate>> Sources(ModArchive archive, IProgress<StepProgress> progress, CancellationToken token)
    {
        var bundles = archive.Files("Quellcode", "*.bundle").ToList();
        if (bundles.Count == 0) return [];
        var links = archive.Files("Quellcode", "quellen.json").Select(file => CoreJson.Load<Dictionary<string, string>>(file)).OfType<Dictionary<string, string>>().SelectMany(pairs => pairs).DistinctBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value);
        var found = new System.Collections.Concurrent.ConcurrentBag<ArchiveUpdate>();
        var done = 0;
        await Parallel.ForEachAsync(bundles, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = token }, async (bundle, stop) =>
        {
            var name = Path.GetFileNameWithoutExtension(bundle);
            var url = links.GetValueOrDefault(name) ?? "https://github.com/" + name.Replace("__", "/");
            // Ist ein Repository verschwunden, bleibt das Archiv eben die letzte Fassung
            if (await Git(["ls-remote", "--heads", "--tags", url], stop) is { } remote && await Git(["bundle", "list-heads", bundle], stop) is { } own && !Refs(remote).IsSubsetOf(Refs(own)))
                found.Add(new("Quellcode", name.Replace("__", "/"), "neue Änderungen", (report, cancel) => Mirror(url, bundle, report, cancel)));
            progress.Report(new StepProgress("Quellcode prüfen", Interlocked.Increment(ref done) * 100.0 / bundles.Count));
        });
        return [.. found.OrderBy(update => update.Name)];
    }

    internal static HashSet<string> Refs(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => Regex.Replace(line.Trim(), @"\s+", " ")).Where(line => line.Contains(" refs/") && !line.EndsWith("^{}")).ToHashSet();

    private static async Task Mirror(string url, string bundle, IProgress<StepProgress> progress, CancellationToken token)
    {
        progress.Report(new StepProgress($"{Path.GetFileNameWithoutExtension(bundle).Replace("__", "/")} laden"));
        var work = Directory.CreateTempSubdirectory("hideout-git-").FullName;
        var (clone, fresh) = (Path.Combine(work, "repo"), bundle + ".part");
        try
        {
            if (await Git(["clone", "-q", "--mirror", url, clone], token) is null || await Git(["-C", clone, "bundle", "create", "-q", fresh, "--all"], token) is null || await Git(["-C", clone, "bundle", "verify", "-q", fresh], token) is null)
                throw new HideoutException($"{url} ließ sich nicht sichern, die alte Fassung bleibt");
            File.Move(fresh, bundle, true);
        }
        finally
        {
            File.Delete(fresh);
            // Git legt seine Dateien schreibgeschützt ab
            foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(work, true);
        }
    }

    /// <summary>Ausgabe von Git oder null bei einem Fehler.</summary>
    private static async Task<string?> Git(string[] arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Verschwundene Repositories fragen sonst nach einem Kennwort
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        using var process = Process.Start(start)!;
        await using var cancel = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        await errors;
        token.ThrowIfCancellationRequested();
        return process.ExitCode == 0 ? output : null;
    }
}
