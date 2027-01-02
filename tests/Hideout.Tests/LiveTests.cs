using System.Diagnostics;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.Tests;

/// <summary>Gegen echte Dienste. Laufen nur mit HIDEOUT_LIVE=1, der Servertest zusätzlich mit HIDEOUT_MODS (Ordner mit beiden Mod-DLLs).</summary>
[Trait("Category", "Live")]
public class LiveTests(ITestOutputHelper output)
{
    private static void Require(bool condition) => Assert.SkipUnless(condition, "Nur mit HIDEOUT_LIVE=1");
    private static bool Live => Environment.GetEnvironmentVariable("HIDEOUT_LIVE") == "1";

    [Fact]
    public async Task Release_und_Patchweg_sind_abrufbar()
    {
        Require(Live);
        var release = (await ReleaseService.Releases()).First(r => r.FullVersion.StartsWith("5."));
        output.WriteLine($"{release.FullVersion} Build {release.Build}");
        var patches = await ReleaseService.Patches();
        var route = ReleaseService.Route(patches, patches.Where(p => p.TargetClientVersion == release.Build).Max(p => p.SourceClientVersion), release.Build);
        Assert.NotEmpty(route);
    }

    [Fact]
    public async Task Readiness_fuer_5_0()
    {
        Require(Live);
        var ready = await ReadinessService.Check("5.0.0");
        output.WriteLine($"{ready.Verdict}: {ready.Ready}+{ready.Alternative}/{ready.Total}");
        foreach (var item in ready.Items) output.WriteLine($"{item.State,-12} {item.Mod.Name} – {item.Detail}");
        Assert.True(ready.Playable);
    }

    [Fact]
    public async Task Auch_nicht_gelistete_Mods_haben_eine_Seite()
    {
        Require(Live);
        var pages = await Forge.Pages([236, 1298, 2357]);
        Assert.All([236, 1298, 2357], id => Assert.StartsWith("https://", pages[id]));
    }

    /// <summary>HollywoodFX nennt als SPT-Version nur „5“, der Filter der Mod-Seite findet es damit nicht.</summary>
    [Fact]
    public async Task Ungenaue_SPT_Angaben_zaehlen_auch()
    {
        Require(Live);
        var best = await Forge.BestVersion(2003, "5.0.1");
        Assert.NotNull(best); Assert.StartsWith("3.", best.Version);
        Assert.Contains(await Forge.ByIds([2003, 236], "5.0.1"), mod => mod.Id == 2003);
        Assert.DoesNotContain(await Forge.ByIds([701], "5.0.1"), mod => mod.Id == 701);
        Assert.Contains(await Forge.Search("HollywoodFX", "5.0.1"), mod => mod.Id == 2003);
        Assert.Equal(best.Version, Assert.Single((await Forge.Updates([(2003, "3.0.0")], "5.0.1")).Updates).Recommended.Version);
        var (updates, current) = await Forge.Updates([(2003, best.Version), (902, "2.0.0")], "5.0.1");
        Assert.DoesNotContain(updates, update => update.Current.ModId == 2003); Assert.Contains(current, mod => mod.ModId == 2003);
        Assert.Equal(ReadyState.Ready, (await ReadinessService.Check("5.0.1")).Items.Single(item => item.Mod.ForgeId == 2003).State);
    }

    /// <summary>SVM tauscht seine Datei öfter ohne neue Versionsnummer aus.</summary>
    [Fact]
    public async Task SVM_laesst_sich_installieren()
    {
        Require(Live);
        using var temp = new TempFolder();
        var manager = new ModManager(new SptInstall(Path.Combine(temp.Path, "spt")));
        var result = await manager.InstallFromForge(236, "5.0.0");
        output.WriteLine($"{result.Mod.Name} {result.Mod.Version}: {result.Mod.Files.Count} Dateien");
        Assert.True(result.Mod.HasServer);
        Assert.Empty(await manager.Updates("5.0.0"));

        // Ein Stand von vor dem letzten Austausch wird als Hotfix erkannt und behoben
        var database = Path.Combine(temp.Path, "spt", "SPT_Runtime", "user", "hideout-control", "mods.json");
        Assert.True(File.Exists(database));
        CoreJson.Save(database, manager.List().Select(mod => mod with { Installed = mod.Installed.AddYears(-1), ArchiveSize = 1 }).ToList());
        Assert.True((await manager.Updates("5.0.0")).Single().Hotfix);
        await manager.UpdateAll("5.0.0");
        Assert.Empty(await manager.Updates("5.0.0"));
    }

    [Fact]
    public async Task Addon_und_Abhaengigkeiten_von_der_Mod_Seite()
    {
        Require(Live);
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        var manager = new ModManager(install);
        await manager.InstallFromForge(3450, "5.0.0");
        var offer = (await manager.Addons()).Single(state => state.Addon.ForFika);
        Assert.True(offer.CanInstall);
        await manager.InstallAddon(offer.Addon.Id);
        foreach (var dll in new[] { "ThatsLit.Core.dll", "ThatsLit.Sync.dll" }) Assert.True(File.Exists(Path.Combine(install.SyncRoot, "BepInEx/plugins/ThatsLit", dll)));

        // Ein alter Stand zieht beide zusammen hoch
        CoreJson.Save(Path.Combine(install.State, "mods.json"), manager.List().Select(mod => mod with { Version = "1.500.0", ModConstraint = mod.AddonId is null ? null : "1.500.0" }).ToList());
        Assert.Empty(await manager.UpdateAll("5.0.0"));
        Assert.Equal(2, manager.List().Count(mod => mod.Enabled && mod.Version == offer.Parent.Version));

        var old = new ModManager(new SptInstall(Path.Combine(temp.Path, "alt")));
        await old.InstallFromForge(791, "4.1.6");
        var brain = old.List().Single(mod => mod.ForgeId == 902);
        Assert.Equal([791], (await old.Dependents(brain, "4.1.6")).Select(mod => mod.ForgeId!.Value));
        old.SetEnabled(brain.Key, false);
        await old.InstallFromForge(791, "4.1.6");
        Assert.True(old.List().Single(mod => mod.ForgeId == 902).Enabled);
    }

    [Fact]
    public async Task Kompletter_Host_und_Player_Ablauf()
    {
        var mods = Environment.GetEnvironmentVariable("HIDEOUT_MODS");
        Require(Live && mods is not null);
        using var temp = new TempFolder();
        var progress = new Progress<StepProgress>();
        var clock = Stopwatch.StartNew();
        var release = (await ReleaseService.Releases()).First(r => r.FullVersion.StartsWith("5.0."));
        var host = new SptInstall(Path.Combine(temp.Path, "host"));
        await SptInstaller.Install(new InstallRequest(host.Root, release, null), progress);
        output.WriteLine($"Server installiert nach {clock.Elapsed.TotalSeconds:0} s: {host.Version()}");
        Assert.Equal(release.FullVersion, host.Version()!.Value.Spt);

        var manager = new ModManager(host);
        using (var server = File.OpenRead(Path.Combine(mods!, "HideoutControl.Server.dll"))) using (var client = File.OpenRead(Path.Combine(mods!, "HideoutControl.Client.dll"))) manager.InstallCompanion(server, client);
        foreach (var id in new[] { 2357, 2326, 1539 }) output.WriteLine((await manager.InstallFromForge(id, release.FullVersion)).Mod.Name);
        Assert.True(manager.List().Single(m => m.ForgeId == 2326).HasClient);
        FikaConfigFile.Save(host.FikaConfig, new FikaOptions { ServerIp = "127.0.0.1", Port = 6971 });

        Assert.True((await ConnectionTest.Host(host, 6971, "10.0.0.1")).ServerOff);
        var control = new ServerController(host, 6971);
        await control.Start();
        try
        {
            await control.WaitReady(TimeSpan.FromSeconds(60));
            output.WriteLine($"Server bereit nach {clock.Elapsed.TotalSeconds:0} s");
            using var admin = HideoutClient.Local(host, 6971)!;
            Assert.True((await admin.Status()).IsAdmin);
            Assert.Equal(TeamMode.FreeForAll, (await admin.Configure(new RoundSettings { Mode = TeamMode.FreeForAll })).Settings.Mode);
            Assert.Equal(100, (await admin.Configure(new RoundSettings { BotGroupShares = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 100]] })).Settings.BotGroupShares[0][9]);

            var invite = Invite.Decode(HideoutClient.CreateInvite(host, "Test", "127.0.0.1", 6971)!.Encode());
            var reached = await ConnectionTest.Player(invite);
            output.WriteLine(reached.Text);
            Assert.True(reached.Ok);
            Assert.Contains("Zertifikat", (await ConnectionTest.Player(invite with { Fingerprint = new string('0', 64) })).Text);
            Assert.Contains("nur Verbindungen von diesem PC", (await ConnectionTest.Host(host, 6971, "10.0.0.1")).Text);
            using var friend = HideoutClient.From(invite);
            Assert.False((await friend.Status()).IsAdmin);
            await Assert.ThrowsAsync<HideoutException>(() => friend.DrawMap());
            using var wrong = HideoutClient.From(invite with { Fingerprint = new string('0', 64) });
            Assert.Contains("Zertifikat", (await Assert.ThrowsAsync<HideoutException>(() => wrong.Status())).Message);

            var player = new SptInstall(Path.Combine(temp.Path, "player"));
            var sync = new SyncClient(player, friend);
            var plan = await sync.Plan();
            await sync.Apply(plan);
            Assert.True((await sync.Plan()).UpToDate);
            Assert.True(File.Exists(Path.Combine(player.Root, "BepInEx/plugins/Fika/Fika.Core.dll")));
            Assert.True(File.Exists(Path.Combine(player.Root, "BepInEx/plugins/HideoutControl/HideoutControl.Client.dll")));

            manager.SetEnabled("forge:2326", false);
            temp.File("player/BepInEx/plugins/eigene.dll");
            plan = await sync.Plan();
            Assert.Contains("BepInEx/plugins/Fika/Fika.Core.dll", plan.Delete);
            Assert.Equal(["BepInEx/plugins/eigene.dll"], plan.Foreign);
            await sync.Apply(plan);
            Assert.False(Directory.Exists(Path.Combine(player.Root, "BepInEx/plugins/Fika")));
            foreach (var finding in LogAnalyzer.Analyze(control.Lines)) output.WriteLine($"Log: {finding}");
            Assert.Empty(LogAnalyzer.Analyze(control.Lines));
        }
        finally { await control.Stop(); }
        Assert.DoesNotContain(control.Lines, line => line.Text.Contains("hart beendet"));
        output.WriteLine($"Fertig nach {clock.Elapsed.TotalSeconds:0} s");
    }
}
