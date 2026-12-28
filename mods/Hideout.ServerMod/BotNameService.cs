using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Spt.Config;

namespace Hideout.ServerMod;

/// <summary>
/// Eigene Namen für KI-PMCs. SPT 5 zieht sie aus pmc.json und nicht mehr aus den Bot-Vorlagen, in die SVM und Bot Callsigns schreiben.
/// Nur beim Start, danach hält SPT die Auswahl im Speicher.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class BotNameService(PmcConfig pmcs, BotConfig bots, ISptLogger<BotNameService> logger)
{
    public void Apply(BotNameSettings settings)
    {
        settings = BotNameSettings.Clean(settings);
        if (settings.Names.Count == 0) return;
        foreach (var pool in pmcs.PmcNames.Values) pool.FirstNames = BotNameSettings.Pool(settings, pool.FirstNames);
        // SPT lässt längere Namen sonst stillschweigend weg
        bots.BotNameLengthLimit = Math.Max(bots.BotNameLengthLimit, settings.Names.Max(name => name.Length));
        logger.Info($"[Hideout] {settings.Names.Count} eigene Namen für KI-PMCs, je Fraktion {string.Join(" und ", pmcs.PmcNames.Values.Select(pool => pool.FirstNames.Count))} im Topf");
    }
}
