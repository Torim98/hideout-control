namespace Hideout.Shared;

/// <summary>Der Stash wächst mit jedem Level um ein paar Zeilen, zusätzlich zu den vier Ausbaustufen im Versteck.</summary>
public static class StashGrowth
{
    public const int HighestLevel = 79;

    public static int Rows(RoundSettings settings, int level) =>
        settings.CustomStash ? Math.Max(0, Math.Min(level, settings.StashMaxLevel) - 1) * settings.StashRowsPerLevel : 0;

    /// <summary>Größe mit vollem Ausbau und höchstem Level.</summary>
    public static int Largest(RoundSettings settings) => settings.StashRows.LastOrDefault() + Rows(settings, HighestLevel);
}

/// <summary>Was im laufenden Server wirklich steht, unabhängig davon, was die Dateien inzwischen sagen.</summary>
public sealed record WorldReport(DateTimeOffset Started, int[] StashRows);
