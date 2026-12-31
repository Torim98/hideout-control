namespace Hideout.Shared;

public enum MicState { Unavailable, Ready, Talking }

/// <summary>
/// Sprechen ohne Taste. Das Mikrofon geht von selbst auf, die Sprechtaste schaltet stumm. Ist es stumm, macht kurzes Tippen
/// es wieder auf, beim Halten spricht man nur so lange.
/// </summary>
public sealed class OpenMic
{
    public const double Tap = 0.4;

    /// <summary>
    /// Bis 30.12.2026 war die Vorgabe „aus“, und BepInEx schreibt Vorgaben fest in die Datei. Solche Dateien stellt die Mod einmal um.
    /// Danach steht dort die neue Vorgabe, ein späteres „aus“ bleibt also.
    /// </summary>
    public static bool HasOldDefault(string config) => config.Replace("\r", "").Contains("# Default value: false\nOpenMic = false\n");

    private MicState _before;
    private double _since;

    public bool Muted { get; private set; }

    /// <returns>true, wenn das Mikrofon jetzt aufgehen soll.</returns>
    public bool Step(MicState state, double now)
    {
        var before = _before;
        _before = state;
        if (state == MicState.Talking && before != MicState.Talking) _since = now;
        // Von selbst endet das Sprechen nie so, also war es die Sprechtaste
        if (state == MicState.Ready && before == MicState.Talking) Muted = !Muted || now - _since >= Tap;
        return state == MicState.Ready && !Muted;
    }
}
