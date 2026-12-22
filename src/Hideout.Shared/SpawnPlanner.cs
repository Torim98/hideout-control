namespace Hideout.Shared;

public readonly record struct SpawnCandidate(string Id, float X, float Y, float Z);

/// <summary>
/// Wählt je Team einen Spawnpunkt. Jeder Client rechnet selbst, deshalb muss das Ergebnis allein aus Karte, Seed und
/// Teamnummer folgen. Der Punkt von Team n hängt nur von den Teams davor ab, Nachzügler verschieben also niemanden.
/// </summary>
public static class SpawnPlanner
{
    public static SpawnCandidate Pick(IEnumerable<SpawnCandidate> candidates, int seed, int team)
    {
        var points = candidates.DistinctBy(point => point.Id).OrderBy(point => point.Id, StringComparer.Ordinal).ToArray();
        if (points.Length == 0) throw new ArgumentException("Keine Spawnpunkte vorhanden", nameof(candidates));

        var state = (ulong)(uint)seed;
        var current = (int)(Next(ref state) % (ulong)points.Length);
        var nearest = new double[points.Length];
        Array.Fill(nearest, double.MaxValue);

        for (var index = 0; index < team % points.Length; index++)
        {
            for (var i = 0; i < points.Length; i++) nearest[i] = Math.Min(nearest[i], DistanceSquared(points[i], points[current]));
            var farthest = nearest.Max();
            if (farthest <= 0) break;
            // Zufall unter allen Punkten, die mindestens 70 % der bestmöglichen Entfernung schaffen
            var options = Enumerable.Range(0, points.Length).Where(i => nearest[i] >= farthest * 0.49).ToArray();
            current = options[(int)(Next(ref state) % (ulong)options.Length)];
        }
        return points[current];
    }

    private static double DistanceSquared(SpawnCandidate a, SpawnCandidate b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return x * x + y * y + z * z;
    }

    // SplitMix64: unabhängig von der .NET-Version identisch
    private static ulong Next(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }
}
