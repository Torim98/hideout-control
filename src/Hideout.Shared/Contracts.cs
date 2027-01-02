namespace Hideout.Shared;

/// <summary>Wie die Spieler eines Raids aufgeteilt werden.</summary>
public enum TeamMode { OneTeam, Teams, FreeForAll }

public enum VictimKind { Ignored, Scav, Elite, PmcBot, Boss, Human, Teammate }

public enum RaidExit { Unknown, Survived, RunThrough, Killed, MissingInAction, Left, Transit }

/// <summary>Punktetabelle. Jeder Raid speichert seine eigene Kopie, spätere Änderungen wirken also nie rückwirkend.</summary>
public sealed record ScoringRules
{
    public int Scav { get; init; } = 1;
    public int Elite { get; init; } = 2;
    public int PmcBot { get; init; } = 3;
    public int Human { get; init; } = 5;
    public int Boss { get; init; } = 10;
    public int Teammate { get; init; } = 0;
    public int Extract { get; init; } = 5;
    public int RunThrough { get; init; } = 1;
    /// <summary>Scav-Kills als Spieler-Scav zählen nicht.</summary>
    public bool ScavKillsCountAsScav { get; init; }
}

/// <summary>Einstellungen für den nächsten Raid.</summary>
public sealed record RoundSettings
{
    public bool Ranked { get; init; } = true;
    public TeamMode Mode { get; init; } = TeamMode.OneTeam;
    public int TeamSize { get; init; } = 2;
    /// <summary>Dasselbe für alle, die als Scav hineingehen. Wie in Tarkov startet ohne andere Wahl jeder für sich.</summary>
    public TeamMode ScavMode { get; init; } = TeamMode.FreeForAll;
    public int ScavTeamSize { get; init; } = 2;
    /// <summary>Scavs und PMCs dürfen in denselben Raid. Fika erlaubt sonst nur die Seite des Hosts.</summary>
    public bool MixedSides { get; init; } = true;
    public bool RandomMap { get; init; } = true;
    /// <summary>Gewertet wird nur, wenn die ausgeloste Karte gespielt wurde.</summary>
    public bool EnforceMap { get; init; } = true;
    public List<string> MapPool { get; init; } = [.. Maps.DefaultPool];
    public bool ScaleBotGroups { get; init; } = true;
    /// <summary>Anteile der KI-PMC-Gruppengrößen je eigener Teamgröße, siehe <see cref="BotGroups"/>.</summary>
    public int[][] BotGroupShares { get; init; } = BotGroups.DefaultShares();
    public DiceSettings Dice { get; init; } = new();
    /// <summary>Airdrops und alles andere, was je Raid wechselt, unabhängig vom Gegner-Würfel.</summary>
    public ConditionSettings Conditions { get; init; } = new();
    public QuestDiceSettings Quests { get; init; } = new();
    public TraderDiceSettings Traders { get; init; } = new();
    /// <summary>Fence verkauft weniger, schlechter und teurer, siehe <see cref="WeakFence"/>.</summary>
    public bool WeakFence { get; init; } = true;
    /// <summary>Gilt ab dem nächsten Serverstart, SPT merkt sich die Namen.</summary>
    public BotNameSettings BotNames { get; init; } = new();
    public bool TeamOnlyNamePlates { get; init; } = true;
    public ScoringRules Rules { get; init; } = new();
    /// <summary>Gilt für alle Spieler und wirkt nur auf die Anzeige, siehe <see cref="Ratings"/>.</summary>
    public RankingMode Ranking { get; init; } = RankingMode.Performance;
    /// <summary>Zeilen des Stashs je Ausbaustufe (10 Felder breit).</summary>
    public int[] StashRows { get; init; } = [10, 20, 30, 40];
    public bool CustomStash { get; init; } = true;
    /// <summary>Zusätzliche Zeilen je Level ab Level 2, siehe <see cref="StashGrowth"/>.</summary>
    public int StashRowsPerLevel { get; init; } = 2;
    public int StashMaxLevel { get; init; } = 45;
    /// <summary>Nur „Zero to hero“ anbieten: Andere Editionen starten mit mehr Items, als in einen kleinen Stash passen.</summary>
    public bool ZeroToHeroOnly { get; init; } = true;
}

/// <summary>Neues Kennwort für die Weboberfläche von SPT.</summary>
public sealed record PasswordChange(string Password)
{
    public const int Shortest = 8;
}

public enum PasswordResult { Changed, Starting, Invalid }

/// <param name="Scav">Scavs und PMCs sind nie im selben Team.</param>
public sealed record TeamInfo(int Index, string Name, List<string> Members, bool Scav = false);

public sealed record RoundState
{
    public RoundSettings Settings { get; init; } = new();
    public string? NextMap { get; init; }
    /// <summary>Bereits ausgeloste Teams für den nächsten Raid, sonst wird beim Raidstart gelost.</summary>
    public List<TeamInfo>? NextTeams { get; init; }
}

public sealed record PlayerInfo(string Id, string Name, int Level, bool Online);

public sealed record ServerStatus(string SptVersion, string ModVersion, int PlayersOnline, int ManifestFiles, RoundState Round, bool IsAdmin)
{
    /// <summary>Kennung der laufenden SPT-Ausgabe samt Baudatum. SPT tauscht Pakete auch ohne neue Versionsnummer aus.</summary>
    public string? SptBuild { get; init; }
}

public sealed record SyncFile(string Path, long Size, string Sha256);

public sealed record SyncManifest(string Revision, List<SyncFile> Files);

public sealed record RosterEntry(string Id, string Name, int Team);

/// <summary>Antwort an die Client-Mod beim Laden in den Raid.</summary>
/// <param name="OwnSpawn">Nicht beim Host starten, sondern am Punkt des eigenen Teams.</param>
public sealed record RaidPlan(string RaidId, TeamMode Mode, int Team, string TeamName, int Seed, bool TeamOnlyNamePlates,
    bool Ranked, string? Map, List<RosterEntry> Roster, bool OwnSpawn = false);

/// <summary>Teamverhalten, das nur der Client messen kann.</summary>
public sealed record TeamTelemetry(string RaidId, double AverageTeamDistance, double SecondsTogether, double SecondsMeasured);

public sealed record KillRecord
{
    public VictimKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public string? VictimId { get; init; }
    public string Weapon { get; init; } = "";
    public string BodyPart { get; init; } = "";
    public double Distance { get; init; }
    public string Time { get; init; } = "";
}

public sealed record PlayerRaid
{
    public string PlayerId { get; init; } = "";
    public string Name { get; init; } = "";
    public int Team { get; init; }
    public bool AsScav { get; init; }
    public RaidExit Exit { get; init; }
    public string ExitName { get; init; } = "";
    public double PlayTimeSeconds { get; init; }
    public List<KillRecord> Kills { get; init; } = [];
    public string? KilledByPlayerId { get; init; }
    public double? AverageTeamDistance { get; init; }
    public double? SecondsTogether { get; init; }
    public double? SecondsMeasured { get; init; }
}

public sealed record RaidRecord
{
    public string Id { get; init; } = "";
    public string Map { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? Ended { get; init; }
    public bool Ranked { get; init; }
    /// <summary>Warum ein eigentlich gewerteter Raid nicht zählt.</summary>
    public string? UnrankedReason { get; init; }
    public TeamMode Mode { get; init; }
    public int TeamSize { get; init; }
    public TeamMode ScavMode { get; init; }
    public int ScavTeamSize { get; init; }
    /// <summary>Der erste Spieler, also der Host, ist als Scav dabei.</summary>
    public bool HostIsScav { get; init; }
    public int Seed { get; init; }
    public ScoringRules Rules { get; init; } = new();
    public List<TeamInfo> Teams { get; init; } = [];
    public List<PlayerRaid> Players { get; init; } = [];
}

public static class Maps
{
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["bigmap"] = "Customs", ["factory4_day"] = "Factory (Tag)", ["factory4_night"] = "Factory (Nacht)",
        ["interchange"] = "Interchange", ["laboratory"] = "The Lab", ["lighthouse"] = "Lighthouse",
        ["rezervbase"] = "Reserve", ["shoreline"] = "Shoreline", ["tarkovstreets"] = "Streets of Tarkov",
        ["woods"] = "Woods", ["sandbox"] = "Ground Zero", ["sandbox_high"] = "Ground Zero (21+)",
        ["icebreaker"] = "Icebreaker", ["labyrinth"] = "The Labyrinth", ["terminal"] = "Terminal",
    };

    public static readonly IReadOnlyList<string> DefaultPool =
        ["bigmap", "factory4_day", "interchange", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox"];

    public static string Display(string? id) => id is null ? "–" : Names.GetValueOrDefault(id, id);

    /// <summary>Tag/Nacht und Level-Varianten gelten als dieselbe Karte.</summary>
    public static bool Same(string? a, string? b) => a is not null && b is not null && Family(a) == Family(b);

    private static string Family(string id)
    {
        id = id.ToLowerInvariant();
        return id.StartsWith("factory4") ? "factory4" : id.StartsWith("sandbox") ? "sandbox" : id;
    }
}
