namespace Hideout.Shared;

/// <summary>Spuren: einzelne Infizierte. Herd: ein verseuchtes Gebiet. Ausbruch: die ganze Karte kippt.</summary>
public enum OutbreakStage { Traces, Nest, Outbreak }

/// <param name="Difficulty">Bestimmt bei Infizierten den Gang: easy schlurft, normal rennt, hard schießt. Schützen nutzen wir nie.</param>
/// <param name="Zone">Leer heißt: Das Spiel wählt selbst.</param>
/// <param name="Time">Sekunden ab Raidbeginn, -1 von Anfang an.</param>
public sealed record InfectedGroup(string Role, string Difficulty, int Size, string Zone, int Time);

/// <summary>Zusammensetzung der Horden einer Karte, so wie Tarkov sie mitbringt.</summary>
public sealed record InfectedKind(string Role, string Difficulty, int Weight);

/// <param name="Infection">Infektionsgrad in Prozent. Tarkov rechnet daraus die Größe einer Horde: Grad mal Obergrenze der Karte, abgerundet.</param>
/// <param name="Crowds">So viele Horden dürfen gleichzeitig entstehen.</param>
/// <param name="Cooldown">Sekunden, bis derselbe Verfolgte die nächste Horde auslösen kann.</param>
/// <param name="Silence">So lange kommen keine Scavs, 0 ohne Stille.</param>
/// <param name="Blackout">Beginn eines Stromausfalls bis zum Raidende, 0 ohne.</param>
public sealed record OutbreakPlan(OutbreakStage Stage, int Infection, int Crowds, int Cooldown, int Silence, int Blackout, List<InfectedGroup> Groups);

public static class Outbreak
{
    public const string Screamer = "infectedScreamer", Tagilla = "infectedTagilla";
    /// <summary>Muss über 0 liegen, damit Tarkov die Infizierten überhaupt steuert, reicht aber auf keiner Karte für eine Horde.</summary>
    public const int NoCrowd = 5;
    /// <summary>Chance in Prozent im vollen Ausbruch.</summary>
    public const int TagillaChance = 10, BlackoutChance = 50;

    private static readonly InfectedKind[] Fallback = [new("infectedAssault", "easy", 1), new("infectedAssault", "normal", 3), new("infectedPmc", "normal", 1)];

    public static bool IsInfected(string? role) => role?.StartsWith("infected", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Schießende Zombies fallen weg.</summary>
    public static List<InfectedKind> Unarmed(IEnumerable<InfectedKind> kinds) => kinds.Where(kind => kind.Weight > 0 && !kind.Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase)).ToList();

    public static OutbreakPlan Plan(int[] shares, int raidSeconds, IEnumerable<InfectedKind> kinds, IReadOnlyList<string> zones, Random random)
    {
        var pool = Unarmed(kinds);
        if (pool.Count == 0) pool = [.. Fallback];
        var weights = pool.Select(kind => kind.Weight).ToArray();
        // Reihum durch gemischte Gebiete, damit sich nicht alles an einem Fleck sammelt
        var order = zones.Count == 0 ? [""] : zones.OrderBy(_ => random.Next()).ToArray();
        var next = 0;
        InfectedGroup Group(int least, int most, int time, string? zone = null)
        {
            var kind = pool[RaidDice.Index(weights, random)];
            return new(kind.Role, kind.Difficulty, random.Next(least, most + 1), zone ?? order[next++ % order.Length], time);
        }

        var groups = new List<InfectedGroup>();
        switch ((OutbreakStage)RaidDice.Index(shares, random))
        {
            case OutbreakStage.Traces:
                for (var i = random.Next(2, 4); i > 0; i--) groups.Add(Group(1, 2, random.Next(2) == 0 ? -1 : random.Next(60, Math.Max(61, (int)(raidSeconds * 0.4)))));
                return new(OutbreakStage.Traces, NoCrowd, 1, raidSeconds, 0, 0, groups);

            case OutbreakStage.Nest:
                for (var i = random.Next(3, 5); i > 0; i--) groups.Add(Group(2, 4, -1, order[0]));
                for (var i = 0; i < 2; i++) groups.Add(new(Screamer, "normal", 1, order[0], -1));
                // Jeder Verfolgte löst höchstens eine Horde aus
                return new(OutbreakStage.Nest, 100, 1, raidSeconds, 0, 0, groups);

            default:
                var silence = random.Next(180, 361);
                for (var i = 0; i < 3; i++) groups.Add(new(Screamer, "normal", 1, "", silence));
                groups.Add(Group(2, 4, silence));
                for (var i = random.Next(4, 7); i > 0; i--) groups.Add(Group(2, 4, silence + random.Next(0, 241)));
                if (RaidConditions.Happens(TagillaChance, random)) groups.Add(new(Tagilla, "normal", 1, order[next % order.Length], silence + random.Next(120, 481)));
                return new(OutbreakStage.Outbreak, 100, 2, 300, silence, RaidConditions.Happens(BlackoutChance, random) ? silence + random.Next(60, 241) : 0, groups);
        }
    }
}

/// <param name="Place">Ort des Ausbruchs, siehe <see cref="Plague.Place"/>.</param>
/// <param name="Left">So viele Raids wirkt er noch nach.</param>
public sealed record PlagueTrail(string Place, int Left);

/// <summary>Nach einem Herd oder Ausbruch steigt die Chance dort und auf den Nachbarkarten und klingt über die nächsten Raids ab. Niemand sagt es den Spielern.</summary>
public static class Plague
{
    /// <summary>Zusätzliche Prozentpunkte direkt danach.</summary>
    public const int Raids = 5, Here = 15, Nearby = 8;

    /// <summary>Tag und Nacht auf Factory und beide Fassungen von Ground Zero sind derselbe Ort.</summary>
    public static string Place(string map)
    {
        var name = map.ToLowerInvariant();
        return name.StartsWith("factory4") ? "factory4" : name.StartsWith("sandbox") ? "sandbox" : name;
    }

    public static int Chance(int basis, string map, IEnumerable<PlagueTrail> trails, IEnumerable<string> neighbours)
    {
        if (basis <= 0) return 0;
        var (here, near) = (Place(map), neighbours.Select(Place).ToHashSet());
        var extra = trails.Select(trail => (trail.Place == here ? Here : near.Contains(trail.Place) ? Nearby : 0) * trail.Left / (double)Raids).DefaultIfEmpty(0).Max();
        return Math.Min(100, basis + (int)Math.Ceiling(extra));
    }

    /// <summary>Nach jedem Raid. Einzelne Infizierte stecken noch keine Karte an.</summary>
    public static List<PlagueTrail> After(IEnumerable<PlagueTrail> trails, string map, OutbreakStage? stage)
    {
        var left = trails.Select(trail => trail with { Left = trail.Left - 1 }).Where(trail => trail.Left > 0).ToList();
        if (stage is not (OutbreakStage.Nest or OutbreakStage.Outbreak)) return left;
        left.RemoveAll(trail => trail.Place == Place(map));
        left.Add(new(Place(map), Raids));
        return left;
    }
}
