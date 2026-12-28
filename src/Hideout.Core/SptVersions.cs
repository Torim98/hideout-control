using Hideout.Shared;

namespace Hideout.Core;

/// <summary>Eine angebotene SPT-Version. <paramref name="Fika"/> ist null, wenn die Mod-Seite nicht antwortet.</summary>
public sealed record SptChoice(SptRelease Release, bool Supported, bool? Fika, bool Recommended = false)
{
    public string Version => Release.FullVersion;
    public bool Playable => Supported && Fika != false;
    public string? Problem => !Supported ? $"SPT {Version} braucht eine neuere Version von Hideout Control" : Fika == false ? $"Fika gibt es für SPT {Version} noch nicht, ohne geht kein Mehrspieler" : null;
    public override string ToString() => $"SPT {Version}" + (!Supported ? " · noch nicht unterstützt" : Fika == false ? " · Fika fehlt noch" : Recommended ? " · empfohlen" : "");
}

/// <summary>Ein Eintrag der Versionsauswahl in der Mod-Ampel.</summary>
public sealed record VersionOption(string Version, string? Note = null)
{
    public override string ToString() => Note is null ? Version : $"{Version} · {Note}";
}

public static class SptVersions
{
    public static readonly int[] FikaMods = [2357, 2326];

    /// <summary>Installierbare Versionen, neueste zuerst. Ältere Linien als die unterstützte fehlen, neuere stehen mit Grund dabei.</summary>
    public static async Task<List<SptChoice>> Choices(CancellationToken token = default)
    {
        var releases = await ReleaseService.Releases(token);
        var fika = new Dictionary<string, bool?>();
        foreach (var version in releases.Select(release => release.FullVersion).Where(Supported).Distinct())
        {
            try { fika[version] = (await Forge.ByIds(FikaMods, version, token)).Select(mod => mod.Id).Intersect(FikaMods).Count() == FikaMods.Length; }
            catch (Exception ex) when (ex is HttpRequestException or HideoutException || ex is OperationCanceledException && !token.IsCancellationRequested) { fika[version] = null; }
        }
        return Build(releases, fika);
    }

    internal static List<SptChoice> Build(IEnumerable<SptRelease> releases, IReadOnlyDictionary<string, bool?> fika)
    {
        var line = Version.Parse(SptSupport.Line);
        var list = releases.Select(release => (Release: release, Number: Version.TryParse(release.FullVersion, out var number) ? number : null))
            .Where(entry => entry.Number is not null && entry.Number >= line).OrderByDescending(entry => entry.Number)
            .Select(entry => new SptChoice(entry.Release, Supported(entry.Release.FullVersion), fika.GetValueOrDefault(entry.Release.FullVersion))).ToList();
        var best = list.FindIndex(choice => choice.Playable);
        if (best >= 0) list[best] = list[best] with { Recommended = true };
        return list;
    }

    /// <summary>Angebotene Versionen samt der installierten, neueste zuerst. SPT bietet je Linie nur die neueste an, die installierte fehlt dort also oft.</summary>
    public static List<VersionOption> Options(IEnumerable<string> offered, string? installed)
    {
        static Version? Number(string? text) => Version.TryParse(text, out var number) ? number : null;
        var own = Number(installed);
        return (own is null ? offered : offered.Append(installed!)).Distinct().OrderByDescending(Number)
            .Select(version => new VersionOption(version, version == installed ? "installiert" : own is not null && Number(version) > own ? "neu" : null)).ToList();
    }

    /// <summary>Die gewünschte Version, sonst die neueste derselben Linie, ohne Wunsch die empfohlene.</summary>
    public static SptChoice Pick(IReadOnlyList<SptChoice> choices, string? wanted)
    {
        var choice = wanted is null ? choices.FirstOrDefault(entry => entry.Recommended)
            : choices.FirstOrDefault(entry => entry.Version == wanted) ?? choices.FirstOrDefault(entry => SptInstaller.SameLine(entry.Version, wanted));
        if (choice is null) throw new HideoutException(wanted is null ? "Gerade gibt es keine SPT-Version, die mit Fika und diesem Hideout Control spielbar ist" : $"SPT {wanted} wird nicht zum Download angeboten oder von Hideout Control nicht unterstützt");
        return choice.Problem is { } problem ? throw new HideoutException(problem) : choice;
    }

    public static bool Supported(string version) => SptInstaller.SameLine(version, SptSupport.Line);
}
