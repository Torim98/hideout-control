namespace Hideout.Shared;

public static class RoleClassifier
{
    // Heißen intern „boss…“, sind aber Wachen
    private static readonly HashSet<string> EliteExceptions = new(StringComparer.OrdinalIgnoreCase) { "bossBoarSniper" };
    // Heißen intern anders, sind aber die Goons und der infizierte Tagilla
    private static readonly HashSet<string> BossExceptions = new(StringComparer.OrdinalIgnoreCase) { "followerBigPipe", "followerBirdEye", "infectedTagilla" };
    private static readonly HashSet<string> Elites = new(StringComparer.OrdinalIgnoreCase)
        { "pmcBot", "exUsec", "arenaFighter", "arenaFighterEvent", "assaultGroup", "peacemaker", "tagillaHelperAgro", "blackDivision" };
    private static readonly HashSet<string> Scavs = new(StringComparer.OrdinalIgnoreCase)
        { "assault", "marksman", "cursedAssault", "crazyAssaultEvent", "skier" };

    public static VictimKind Classify(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return VictimKind.Ignored;
        if (role.Equals("pmcUSEC", StringComparison.OrdinalIgnoreCase) || role.Equals("pmcBEAR", StringComparison.OrdinalIgnoreCase)) return VictimKind.PmcBot;
        if (BossExceptions.Contains(role)) return VictimKind.Boss;
        if (EliteExceptions.Contains(role) || Elites.Contains(role)) return VictimKind.Elite;
        if (role.StartsWith("boss", StringComparison.OrdinalIgnoreCase)) return VictimKind.Boss;
        if (role.StartsWith("follower", StringComparison.OrdinalIgnoreCase) || role.StartsWith("sectant", StringComparison.OrdinalIgnoreCase)) return VictimKind.Elite;
        if (Scavs.Contains(role) || role.StartsWith("infected", StringComparison.OrdinalIgnoreCase)) return VictimKind.Scav;
        return VictimKind.Ignored;
    }
}

public static class Scorer
{
    public static int PointsFor(KillRecord kill, ScoringRules rules, bool asScav) => kill.Kind switch
    {
        VictimKind.Scav => asScav && !rules.ScavKillsCountAsScav ? 0 : rules.Scav,
        VictimKind.Elite => rules.Elite,
        VictimKind.PmcBot => rules.PmcBot,
        VictimKind.Boss => rules.Boss,
        VictimKind.Human => rules.Human,
        VictimKind.Teammate => rules.Teammate,
        _ => 0,
    };

    public static int ExitPoints(RaidExit exit, ScoringRules rules) => exit switch
    {
        RaidExit.Survived => rules.Extract,
        RaidExit.RunThrough => rules.RunThrough,
        _ => 0,
    };

    public static int Points(PlayerRaid player, ScoringRules rules) =>
        player.Kills.Sum(kill => PointsFor(kill, rules, player.AsScav)) + ExitPoints(player.Exit, rules);
}
