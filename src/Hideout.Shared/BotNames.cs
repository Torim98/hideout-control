namespace Hideout.Shared;

/// <summary>Eigene Namen für KI-PMCs.</summary>
public sealed record BotNameSettings
{
    public const int LongestName = 40, MostNames = 5000;

    public List<string> Names { get; init; } = [];
    /// <summary>Die Namen von SPT entfallen, sonst kommen die eigenen dazu.</summary>
    public bool OnlyOwn { get; init; }

    public static BotNameSettings Clean(BotNameSettings? own) => own is null ? new() : own with
    {
        Names = (own.Names ?? []).Select(name => new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim()).Where(name => name.Length is > 0 and <= LongestName)
            .Distinct(StringComparer.Ordinal).Take(MostNames).ToList(),
    };

    public static List<string> Parse(string? text) => Clean(new BotNameSettings { Names = [.. (text ?? "").Split('\n')] }).Names;

    /// <summary>Alle Namen, aus denen der Server zieht.</summary>
    public static List<string> Pool(BotNameSettings settings, IEnumerable<string> original)
    {
        settings = Clean(settings);
        return settings.OnlyOwn && settings.Names.Count > 0 ? settings.Names : original.Concat(settings.Names).Distinct(StringComparer.Ordinal).ToList();
    }
}
