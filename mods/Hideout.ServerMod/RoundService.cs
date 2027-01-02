using Hideout.Shared;
using Path = System.IO.Path;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Profile;

namespace Hideout.ServerMod;

/// <summary>Auslosung, laufende Raids und ihre Ergebnisse.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class RoundService(Storage storage, SaveServer saveServer, ProfileActivityService activity, WeaponNames weaponNames,
    WorldTweaks world, ISptLogger<RoundService> logger)
{
    private static readonly TimeSpan RaidLifetime = TimeSpan.FromHours(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, RaidRecord> _active = [];
    private readonly Dictionary<string, TeamTelemetry> _telemetry = [];
    private RoundState? _state;
    private string StatePath => Path.Combine(storage.Data, "round.json");

    public RoundState State
    {
        get { lock (_gate) return _state ??= RoundLogic.EnsureMap(storage.Read<RoundState>(StatePath) ?? new RoundState()); }
    }

    public RoundState Configure(RoundSettings settings)
    {
        lock (_gate) Save(RoundLogic.Configure(State, settings));
        ApplyWorld();
        return State;
    }

    public RoundState DrawMap()
    {
        lock (_gate) Save(RoundLogic.DrawMap(State));
        return State;
    }

    public RoundState DrawTeams(List<string> participants)
    {
        lock (_gate)
        {
            var known = Players().Select(player => player.Id).ToHashSet();
            Save(RoundLogic.DrawTeams(State, participants.Where(known.Contains)));
        }
        ApplyWorld();
        return State;
    }

    public void ApplyWorld()
    {
        world.Apply(State.Settings, ExpectedPlayers());
    }

    /// <summary>So viele Spieler, wie im nächsten Raid zu erwarten sind.</summary>
    public int ExpectedPlayers() => Math.Max(1, State.NextTeams?.Sum(team => team.Members.Count) ?? Players().Count(player => player.Online));

    public List<PlayerInfo> Players() => saveServer.GetProfiles()
        .Where(entry => entry.Value.CharacterData?.PmcData?.Info?.Nickname is { Length: > 0 } name && !name.StartsWith("headless_", StringComparison.OrdinalIgnoreCase))
        .Select(entry => new PlayerInfo(entry.Key.ToString(), entry.Value.CharacterData!.PmcData!.Info!.Nickname!,
            entry.Value.CharacterData.PmcData.Info.Level ?? 1, activity.ActiveWithinLastMinutes(entry.Key, 5)))
        .OrderBy(player => player.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Wird von jedem Client beim Laden aufgerufen. Der erste Aufruf legt den Raid an und lost bei Bedarf die Teams.</summary>
    public RaidPlan PlanFor(string raidId, string map, string playerId, bool scav = false)
    {
        lock (_gate)
        {
            CloseStale();
            if (!_active.TryGetValue(raidId, out var raid)) _active[raidId] = raid = Open(raidId, map, scav);
            var (mode, size) = ModeOf(raid, scav);
            var team = TeamDraw.AddLate(raid.Teams, playerId, mode, size, scav);
            var names = Players().ToDictionary(player => player.Id, player => player.Name);
            var roster = raid.Teams.SelectMany(t => t.Members.Select(id => new RosterEntry(id, names.GetValueOrDefault(id, id), t.Index))).ToList();
            // Zum Host kann nur, wer auf seiner Seite ist: Scavs und PMCs haben verschiedene Startpunkte
            return new RaidPlan(raidId, mode, team, TeamDraw.NameOf(team), raid.Seed, State.Settings.TeamOnlyNamePlates, raid.Ranked, raid.Map, roster, mode != TeamMode.OneTeam || scav != raid.HostIsScav);
        }
    }

    private static (TeamMode Mode, int Size) ModeOf(RaidRecord raid, bool scav) => scav ? (raid.ScavMode, raid.ScavTeamSize) : (raid.Mode, raid.TeamSize);

    /// <summary>Ob der Spieler in seinem laufenden Raid als Scav unterwegs ist, null ohne laufenden Raid.</summary>
    public bool? IsScavInRaid(string playerId)
    {
        lock (_gate) return _active.Values.Where(raid => raid.Players.All(player => player.PlayerId != playerId)).OrderByDescending(raid => raid.Started)
            .SelectMany(raid => raid.Teams).FirstOrDefault(team => team.Members.Contains(playerId))?.Scav;
    }

    public void AddTelemetry(string playerId, TeamTelemetry telemetry)
    {
        lock (_gate)
        {
            // Telemetrie und Raid-Ergebnis kommen in beliebiger Reihenfolge an
            if (_active.TryGetValue(telemetry.RaidId, out var raid))
            {
                var index = raid.Players.FindIndex(player => player.PlayerId == playerId);
                if (index >= 0)
                {
                    raid.Players[index] = With(raid.Players[index], telemetry);
                    SaveRaid(raid);
                    return;
                }
            }
            else if (storage.Read<RaidRecord>(RaidPath(telemetry.RaidId)) is { } closed)
            {
                var index = closed.Players.FindIndex(player => player.PlayerId == playerId);
                if (index >= 0)
                {
                    closed.Players[index] = With(closed.Players[index], telemetry);
                    SaveRaid(closed);
                }
                return;
            }
            _telemetry[$"{telemetry.RaidId}|{playerId}"] = telemetry;
        }
    }

    public List<RaidRecord> Raids() => Directory.EnumerateFiles(storage.Raids, "*.json")
        .Select(path =>
        {
            try { return storage.Read<RaidRecord>(path); }
            catch (Exception ex) { logger.Warning($"[Hideout] {Path.GetFileName(path)} ist nicht lesbar: {ex.Message}"); return null; }
        })
        .OfType<RaidRecord>().OrderByDescending(raid => raid.Started).ToList();

    /// <summary>Liest das Ergebnis aus, bevor SPT das Profil weiterverarbeitet.</summary>
    public (PlayerRaid Player, string Map)? Capture(MongoId sessionId, EndLocalRaidRequestData request)
    {
        var results = request.Results;
        if (results?.Profile is null || request.ServerId is null) return null;
        var nickname = saveServer.GetProfiles().GetValueOrDefault(sessionId)?.CharacterData?.PmcData?.Info?.Nickname;
        if (nickname is null || nickname.StartsWith("headless_", StringComparison.OrdinalIgnoreCase)) return null;

        var humans = Identities();
        var self = sessionId.ToString();
        var kills = (results.Profile.Stats?.Eft?.Victims ?? [])
            .Select(victim => ToKill(victim, humans, self)).OfType<KillRecord>().ToList();
        var killer = results.KillerId?.ToString();
        var details = request.ServerId.Split('.');

        return (new PlayerRaid
        {
            PlayerId = self,
            Name = nickname,
            AsScav = details.Length > 1 && !details[1].Contains("pmc", StringComparison.OrdinalIgnoreCase),
            Exit = results.Result switch
            {
                ExitStatus.SURVIVED => RaidExit.Survived,
                ExitStatus.RUNNER => RaidExit.RunThrough,
                ExitStatus.KILLED => RaidExit.Killed,
                ExitStatus.MISSINGINACTION => RaidExit.MissingInAction,
                ExitStatus.LEFT => RaidExit.Left,
                ExitStatus.TRANSIT => RaidExit.Transit,
                _ => RaidExit.Unknown,
            },
            ExitName = results.ExitName ?? "",
            PlayTimeSeconds = results.PlayTime ?? 0,
            Kills = kills,
            KilledByPlayerId = killer is not null && humans.TryGetValue(killer, out var human) && human != self ? human : null,
        }, details[0].ToLowerInvariant());
    }

    public void Commit(PlayerRaid player, string map)
    {
        lock (_gate)
        {
            var raid = FindRaid(player.PlayerId, map, player.AsScav);
            var (mode, size) = ModeOf(raid, player.AsScav);
            var team = TeamDraw.AddLate(raid.Teams, player.PlayerId, mode, size, player.AsScav);
            var mates = raid.Teams[team].Members;
            player = player with
            {
                Team = team,
                Kills = player.Kills.Select(kill => kill.Kind == VictimKind.Human && mates.Contains(kill.VictimId!) ? kill with { Kind = VictimKind.Teammate } : kill).ToList(),
            };
            if (_telemetry.Remove($"{raid.Id}|{player.PlayerId}", out var telemetry)) player = With(player, telemetry);
            raid.Players.Add(player);

            var finished = raid.Teams.SelectMany(t => t.Members).All(id => raid.Players.Any(p => p.PlayerId == id));
            if (finished) raid = raid with { Ended = DateTimeOffset.UtcNow };
            SaveRaid(raid);
            if (finished) _active.Remove(raid.Id); else _active[raid.Id] = raid;
            logger.Info($"[Hideout] {player.Name}: {player.Exit}, {player.Kills.Count} Kills, {Scorer.Points(player, raid.Rules)} Punkte{(raid.Ranked ? "" : " (ungewertet)")}");
        }
    }

    private RaidRecord FindRaid(string playerId, string map, bool scav)
    {
        CloseStale();
        bool Waiting(RaidRecord raid) => Maps.Same(raid.Map, map) && raid.Players.All(p => p.PlayerId != playerId);
        var raid = _active.Values.Where(r => Waiting(r) && r.Teams.Any(t => t.Members.Contains(playerId))).MaxBy(r => r.Started)
            ?? _active.Values.Where(Waiting).MaxBy(r => r.Started);
        if (raid is not null) return raid;
        // Ohne Client-Mod meldet niemand den Start: dann entsteht der Raid mit dem ersten Ergebnis
        raid = Open(Guid.NewGuid().ToString("N"), map, scav);
        return _active[raid.Id] = raid;
    }

    private RaidRecord Open(string id, string map, bool scav)
    {
        var state = State;
        var settings = state.Settings;
        var online = Players().Where(player => player.Online).Select(player => player.Id);
        var seed = Random.Shared.Next();
        var (mode, size) = scav ? (settings.ScavMode, settings.ScavTeamSize) : (settings.Mode, settings.TeamSize);
        // Vorab ausgeloste Teams gelten für PMCs, ein Scav-Raid lässt sie stehen
        var teams = !scav && state.NextTeams is { } drawn ? drawn : mode == TeamMode.OneTeam ? [] : TeamDraw.Draw(online, mode, size, seed, scav);
        var keep = scav ? state.NextTeams : null;
        var wrongMap = settings.RandomMap && settings.EnforceMap && state.NextMap is not null && !Maps.Same(state.NextMap, map);
        var raid = new RaidRecord
        {
            Id = id, Map = map.ToLowerInvariant(), Started = DateTimeOffset.UtcNow, Mode = settings.Mode, TeamSize = settings.TeamSize, Seed = seed,
            ScavMode = settings.ScavMode, ScavTeamSize = settings.ScavTeamSize, HostIsScav = scav,
            Rules = settings.Rules, Teams = teams, Ranked = settings.Ranked && !wrongMap,
            UnrankedReason = settings.Ranked && wrongMap ? $"Ausgelost war {Maps.Display(state.NextMap)}" : null,
        };
        // Nächste Runde sofort vorbereiten. Bei falscher Karte bleibt die Auslosung stehen.
        Save(wrongMap ? state with { NextTeams = keep } : RoundLogic.EnsureMap(state with { NextTeams = keep, NextMap = null }, state.NextMap));
        logger.Info($"[Hideout] Raid auf {Maps.Display(map)}, {(scav ? "Scavs" : "PMCs")} {mode}, {(raid.Ranked ? "gewertet" : "ungewertet")}");
        return raid;
    }

    private void CloseStale()
    {
        foreach (var raid in _active.Values.Where(raid => DateTimeOffset.UtcNow - raid.Started > RaidLifetime).ToList())
        {
            _active.Remove(raid.Id);
            if (raid.Players.Count > 0) SaveRaid(raid with { Ended = DateTimeOffset.UtcNow });
        }
    }

    /// <summary>PMC- und Scav-ID jedes Spielers auf seine Profil-ID.</summary>
    private Dictionary<string, string> Identities()
    {
        var map = new Dictionary<string, string>();
        foreach (var (id, profile) in saveServer.GetProfiles())
        {
            map[id.ToString()] = id.ToString();
            if (profile.CharacterData?.PmcData?.Id is { } pmc) map[pmc.ToString()] = id.ToString();
            if (profile.CharacterData?.ScavData?.Id is { } scav) map[scav.ToString()] = id.ToString();
            if (profile.ProfileInfo?.ScavengerId is { } scavenger) map[scavenger.ToString()] = id.ToString();
        }
        return map;
    }

    private KillRecord? ToKill(Victim victim, Dictionary<string, string> humans, string self)
    {
        var human = victim.ProfileId is { } id ? humans.GetValueOrDefault(id.ToString()) : null;
        if (human == self) return null;
        return new KillRecord
        {
            Kind = human is not null ? VictimKind.Human : RoleClassifier.Classify(victim.Role),
            VictimId = human, Name = victim.Name ?? "", Role = victim.Role ?? "", Weapon = weaponNames.Resolve(victim.Weapon),
            BodyPart = victim.BodyPart ?? "", Distance = Math.Round(victim.Distance ?? 0, 1), Time = victim.Time ?? "",
        };
    }

    private static PlayerRaid With(PlayerRaid player, TeamTelemetry telemetry) => player with
    {
        AverageTeamDistance = telemetry.AverageTeamDistance, SecondsTogether = telemetry.SecondsTogether, SecondsMeasured = telemetry.SecondsMeasured,
    };

    private string RaidPath(string id) => Path.Combine(storage.Raids, $"{string.Concat(id.Where(char.IsLetterOrDigit))}.json");
    private void SaveRaid(RaidRecord raid) => storage.Write(RaidPath(raid.Id), raid);
    private void Save(RoundState state) => storage.Write(StatePath, _state = state);
}
