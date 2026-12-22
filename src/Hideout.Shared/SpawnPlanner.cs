namespace Hideout.Shared;

public readonly record struct SpawnCandidate(string Id, float X, float Y, float Z);

/// <summary>
/// Wählt je Team einen Spawnpunkt. Jeder Client rechnet selbst, deshalb muss das Ergebnis allein aus Karte, Seed und
/// Teamnummer folgen. Der Punkt von Team n hängt nur von den Teams davor ab, Nachzügler verschieben also niemanden.
/// </summary>
public static class SpawnPlanner
{
    /// <summary>Meter zwischen zwei Teams, mindestens.</summary>
    private const double MinimumDistance = 120;

    public static SpawnCandidate Pick(IEnumerable<SpawnCandidate> candidates, int seed, int team)
    {
        var points = candidates.DistinctBy(point => point.Id).OrderBy(point => point.Id, StringComparer.Ordinal).ToArray();
        if (points.Length == 0) throw new ArgumentException("Keine Spawnpunkte vorhanden", nameof(candidates));

        // Zufällig über die ganze Karte. Nur direkt neben einem anderen Team startet niemand, auf kleinen Karten entsprechend enger.
        var width = Math.Sqrt(points.Max(a => points.Max(b => DistanceSquared(a, b))));
        var distance = Math.Min(MinimumDistance, width * 0.2);
        var state = (ulong)(uint)seed;
        var nearest = new double[points.Length];
        Array.Fill(nearest, double.MaxValue);
        var current = 0;
        for (var index = 0; index <= team; index++)
        {
            var options = Options(nearest, distance);
            current = options[(int)(Next(ref state) % (ulong)options.Length)];
            for (var i = 0; i < points.Length; i++) nearest[i] = Math.Min(nearest[i], DistanceSquared(points[i], points[current]));
        }
        return points[current];
    }

    /// <summary>Wird es eng, sinkt der Abstand schrittweise. Erst wenn alle Punkte vergeben sind, werden sie doppelt genutzt.</summary>
    private static int[] Options(double[] nearest, double distance)
    {
        for (; distance >= 1; distance /= 2)
        {
            var free = Enumerable.Range(0, nearest.Length).Where(i => nearest[i] >= distance * distance).ToArray();
            if (free.Length > 0) return free;
        }
        var unused = Enumerable.Range(0, nearest.Length).Where(i => nearest[i] > 0).ToArray();
        return unused.Length > 0 ? unused : Enumerable.Range(0, nearest.Length).ToArray();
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
