namespace Hideout.Shared;

/// <summary>Zustandswechsel der Runde. Nutzen sowohl der Server als auch die App, solange der Server aus ist.</summary>
public static class RoundLogic
{
    public static RoundState Configure(RoundState old, RoundSettings settings)
    {
        settings = settings with { TeamSize = Math.Clamp(settings.TeamSize, 2, BotGroups.LargestTeam), ScavTeamSize = Math.Clamp(settings.ScavTeamSize, 2, BotGroups.LargestTeam), BotGroupShares = BotGroups.Clean(settings.BotGroupShares), Dice = DiceSettings.Clean(settings.Dice), Conditions = ConditionSettings.Clean(settings.Conditions), Quests = QuestDiceSettings.Clean(settings.Quests), Traders = TraderDiceSettings.Clean(settings.Traders), BotNames = BotNameSettings.Clean(settings.BotNames), StashRowsPerLevel = Math.Clamp(settings.StashRowsPerLevel, 0, 10), StashMaxLevel = Math.Clamp(settings.StashMaxLevel, 2, StashGrowth.HighestLevel), MapPool = settings.MapPool.Where(Maps.Names.ContainsKey).Distinct().ToList() };
        var regroup = old.Settings.Mode != settings.Mode || old.Settings.TeamSize != settings.TeamSize;
        var keepMap = settings.RandomMap && old.NextMap is not null && settings.MapPool.Contains(old.NextMap);
        return EnsureMap(new RoundState { Settings = settings, NextTeams = regroup ? null : old.NextTeams, NextMap = keepMap ? old.NextMap : null });
    }

    public static RoundState DrawMap(RoundState state) => EnsureMap(state with { NextMap = null }, state.NextMap);

    public static RoundState DrawTeams(RoundState state, IEnumerable<string> players) =>
        state with { NextTeams = TeamDraw.Draw(players, state.Settings.Mode, state.Settings.TeamSize, Random.Shared.Next()) };

    /// <summary>Lost eine Karte, falls noch keine feststeht. Dieselbe Karte kommt nicht zweimal hintereinander.</summary>
    public static RoundState EnsureMap(RoundState state, string? avoid = null)
    {
        if (!state.Settings.RandomMap || state.NextMap is not null || state.Settings.MapPool.Count == 0) return state;
        var pool = state.Settings.MapPool.Where(map => map != avoid).ToList();
        if (pool.Count == 0) pool = state.Settings.MapPool;
        return state with { NextMap = pool[Random.Shared.Next(pool.Count)] };
    }
}
