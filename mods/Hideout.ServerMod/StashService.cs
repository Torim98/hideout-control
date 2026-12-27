using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Vergibt Stash-Zeilen nach Level. SPT zählt je Profil nur einen einzigen Zeilen-Bonus, in den auch Prestige und Käufe fließen.
/// Deshalb merkt sich der Dienst seinen eigenen Anteil und ändert nur diesen.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class StashService(RoundService rounds, SaveServer saveServer, TemplateTable templates, Storage storage, ISptLogger<StashService> logger)
{
    private sealed record Grant(string Bonus, int Rows);

    private readonly Lock _gate = new();
    private Dictionary<string, Grant>? _grants;
    private string GrantPath => Path.Combine(storage.Data, "stash.json");

    public void ApplyAll()
    {
        foreach (var id in saveServer.GetProfiles().Keys.ToList()) Apply(id);
    }

    public void Apply(MongoId profileId)
    {
        if (saveServer.GetProfiles().GetValueOrDefault(profileId)?.CharacterData?.PmcData is not { Bonuses: not null, Info.Level: { } level, Inventory: not null } pmc) return;
        lock (_gate)
        {
            _grants ??= storage.Read<Dictionary<string, Grant>>(GrantPath) ?? [];
            var bonus = pmc.Bonuses.FirstOrDefault(entry => entry.Type == BonusType.StashRows);
            // Nach einem Wipe ist der alte Bonus weg, dann zählt auch der gemerkte Anteil nicht mehr
            var granted = bonus is not null && _grants.GetValueOrDefault(profileId.ToString()) is { } grant && grant.Bonus == bonus.Id.ToString() ? Math.Min(grant.Rows, (int)(bonus.Value ?? 0)) : 0;
            var foreign = (int)(bonus?.Value ?? 0) - granted;
            // Belegte Zeilen bleiben immer erreichbar
            var target = Math.Max(StashGrowth.Rows(rounds.State.Settings, level), Math.Min(granted, StashSpace.UsedRows(pmc, templates) - StashSpace.BaseRows(pmc, templates) - foreign));
            if (target == granted) return;

            if (bonus is null) pmc.Bonuses.Add(bonus = new Bonus { Id = new MongoId(), Type = BonusType.StashRows, Value = 0, IsPassive = true, IsVisible = true, IsProduction = false });
            bonus.Value = foreign + target;
            _grants[profileId.ToString()] = new Grant(bonus.Id.ToString(), target);
            storage.Write(GrantPath, _grants);
        }
        _ = Save(profileId);
    }

    /// <summary>Profil und gemerkter Anteil gehören zusammen, deshalb nicht auf das nächste automatische Speichern warten.</summary>
    private async Task Save(MongoId profileId)
    {
        try { await saveServer.SaveProfileAsync(profileId); }
        catch (Exception ex) { logger.Error($"[Hideout] Profil nach Stash-Änderung nicht gespeichert: {ex.Message}", ex); }
    }
}

public static class StashSpace
{
    /// <summary>Unterste belegte Zeile im Stash.</summary>
    public static int UsedRows(PmcData pmc, TemplateTable templates)
    {
        if (pmc.Inventory?.Items is not { } items || pmc.Inventory.Stash is not { } stash) return 0;
        var max = 0;
        foreach (var item in items.Where(item => item.ParentId == stash.ToString()))
        {
            if (SPTarkov.Server.Core.Extensions.ItemExtensions.GetParsedLocation(item) is not { } location) continue;
            var size = templates.Items.TryGetValue(item.Template, out var template) ? Math.Max(template.Properties?.Height ?? 1, template.Properties?.Width ?? 1) : 1;
            max = Math.Max(max, (location.Y ?? 0) + size);
        }
        return max;
    }

    /// <summary>Zeilen der Ausbaustufe, ohne Boni.</summary>
    public static int BaseRows(PmcData pmc, TemplateTable templates) =>
        pmc.Inventory?.Items?.Find(item => item.Id == pmc.Inventory.Stash) is { } stash && templates.Items.TryGetValue(stash.Template, out var template)
            ? template.Properties?.Grids?.FirstOrDefault()?.Properties?.CellsV ?? 0 : 0;

    public static int BonusRows(PmcData pmc) => (int)(pmc.Bonuses?.FirstOrDefault(entry => entry.Type == BonusType.StashRows)?.Value ?? 0);
}

/// <summary>Kurz bevor das Spiel ein Profil lädt, passt der Bonus zum aktuellen Level.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class StashPatch : AbstractPatch
{
    private static StashService _stash = null!;
    private static ISptLogger<StashPatch> _logger = null!;

    public StashPatch(StashService stash, ISptLogger<StashPatch> logger) => (_stash, _logger) = (stash, logger);

    protected override MethodBase GetTargetMethod() => typeof(ProfileController).GetMethod(nameof(ProfileController.GetCompleteProfile))!;

    [PatchPrefix]
    public static void Prefix(MongoId sessionId)
    {
        try { _stash.Apply(sessionId); }
        catch (Exception ex) { _logger.Error($"[Hideout] Stash-Zeilen nicht angepasst: {ex.Message}", ex); }
    }
}
