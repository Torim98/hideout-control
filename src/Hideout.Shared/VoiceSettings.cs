using System;
using System.Text.RegularExpressions;

namespace Hideout.Shared;

/// <summary>Einstellungen des Sprachchats, die Tarkov und Fika zusammen anders behandeln, als die Regler es sagen.</summary>
public static class VoiceSettings
{
    public const int DefaultBoost = 200, MinBoost = 50, MaxBoost = 500;

    /// <summary>Schaltet „VoipEnabled“ in der Sound.ini des Spiels ein. Alles andere bleibt Zeichen für Zeichen gleich.</summary>
    public static string SwitchOn(string soundIni) => Regex.Replace(soundIni, "(\"VoipEnabled\"\\s*:\\s*)false", "${1}true");

    /// <returns>Faktor für die Stimme der Mitspieler, 1 ist unverändert.</returns>
    public static float Gain(int slider, int boost) => Math.Clamp(slider, 0, 100) / 100f * Math.Clamp(boost, MinBoost, MaxBoost) / 100f;
}
