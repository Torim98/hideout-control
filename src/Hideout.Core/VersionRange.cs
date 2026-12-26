namespace Hideout.Core;

/// <summary>Versionsangaben der Mod-Seite wie „1.500.1“, „~1.0“ oder „>=1.0.3“. Sie folgt den Regeln von Composer: ~1.0 reicht bis unter 2.0, ~1.0.0 bis unter 1.1.</summary>
public static class VersionRange
{
    public static Version Parse(string text) => Read(text)?.Full ?? new Version(0, 0, 0, 0);

    public static bool Matches(string version, string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return true;
        if (Read(version) is not { } have) return version == range;
        return range.Split('|', StringSplitOptions.RemoveEmptyEntries).Any(part =>
            part.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } rules && rules.All(rule => Rule(have.Full, rule)));
    }

    private static bool Rule(Version have, string rule)
    {
        if (rule is "*" or "x") return true;
        var sign = new string(rule.TakeWhile(c => "<>=!~^".Contains(c)).ToArray());
        var text = rule[sign.Length..];
        var wild = text.EndsWith(".*") || text.EndsWith(".x");
        if (Read(wild ? text[..^2] : text) is not { } want) return false;
        var (low, count) = want;
        if (wild) return sign is "" or "=" && have >= low && have < Next(low, count - 1);
        return sign switch
        {
            "" or "=" or "==" => have == low,
            "!=" => have != low,
            ">" => have > low, ">=" => have >= low, "<" => have < low, "<=" => have <= low,
            "~" => have >= low && have < Next(low, Math.Max(0, count - 2)),
            "^" => have >= low && have < Next(low, low.Major > 0 || count == 1 ? 0 : low.Minor > 0 || count == 2 ? 1 : 2),
            _ => false,
        };
    }

    /// <summary>Erhöht die Stelle und setzt alles dahinter auf null.</summary>
    private static Version Next(Version version, int place)
    {
        int[] parts = [version.Major, version.Minor, version.Build, version.Revision];
        parts[place]++;
        for (var index = place + 1; index < 4; index++) parts[index] = 0;
        return new Version(parts[0], parts[1], parts[2], parts[3]);
    }

    private static (Version Full, int Count)? Read(string text)
    {
        var parts = text.Trim().TrimStart('v', 'V').Split('-', '+')[0].Split('.');
        if (parts.Length is 0 or > 4) return null;
        var numbers = new int[4];
        for (var index = 0; index < parts.Length; index++) if (!int.TryParse(parts[index], System.Globalization.NumberStyles.None, null, out numbers[index])) return null;
        return (new Version(numbers[0], numbers[1], numbers[2], numbers[3]), parts.Length);
    }
}
