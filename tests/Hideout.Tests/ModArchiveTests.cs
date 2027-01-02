using Hideout.Core;
using Xunit;

namespace Hideout.Tests;

public class ModArchiveTests
{
    private static ForgeVersion V(string version, string? spt) => new(1, version, "https://x/y", spt, 10, null, null);

    [Fact]
    public void Waehlt_je_SPT_Version_die_passende_Datei()
    {
        var mod = new ForgeMod(902, "BigBrain", null, null, 5, null, null, [V("2.0.0", "~5.0.0"), V("1.5.0", "~4.1.0"), V("1.4.0", "")]);
        Assert.Equal("2.0.0", ModArchive.Fit(mod, "5.0.1")!.Version);
        Assert.Equal("1.5.0", ModArchive.Fit(mod, "4.1.7")!.Version);
        Assert.Null(ModArchive.Fit(mod, "3.9.8"));
    }

    [Theory]
    [InlineData("5", true, false)]
    [InlineData("5.0", true, false)]
    [InlineData("5.0.X || 4.1.X", true, true)]
    [InlineData("~5.0.0", true, false)]
    [InlineData("~4.1", false, true)]
    [InlineData("4.1.x", false, true)]
    [InlineData("~4.0 <4.1.0", false, false)]
    [InlineData(">=4.1.0 <5.0.0", false, true)]
    [InlineData("4.1.6", false, false)]
    public void Versteht_auch_ungenaue_Versionsangaben(string constraint, bool newest, bool older)
    {
        var mod = new ForgeMod(1, "M", null, null, 1, null, null, [V("1.0.0", constraint)]);
        Assert.Equal((newest, older), (ModArchive.Fit(mod, "5.0.1") is not null, ModArchive.Fit(mod, "4.1.7") is not null));
    }

    [Fact]
    public void Erkennt_vorhandene_Mods_am_Dateinamen()
    {
        using var temp = new TempFolder();
        temp.File("Mods/" + ModArchive.FileStem("902", "BigBrain: A/B*", "1.5.0") + ".zip");
        temp.File("Mods/" + ModArchive.FileStem("1055", "That's Lit", "1.0.0-beta 2") + ".7z");
        temp.File("Mods/77-Halb-1.0.0.laden.part");
        var index = new ModArchive([temp.Path]).Index();
        Assert.True(ModArchive.Has(index, "902", "1.5.0"));
        Assert.False(ModArchive.Has(index, "902", "2.0.0"));
        Assert.False(ModArchive.Has(index, "90", "1.5.0"));
        Assert.True(ModArchive.Has(index, "1055", "1.0.0-beta 2"));
        Assert.False(ModArchive.Has(index, "77", null));
    }

    [Fact]
    public void Listet_den_Bestand_und_erkennt_halbe_Patches()
    {
        using var temp = new TempFolder();
        temp.File("SPT-5.0.1-20270101-1.zip.001"); temp.File("SPT-5.0.1-20270101-1.zip.002"); temp.File("SPT-5.0.1-20270102-1.zip.001.part");
        temp.File("Quellcode/Chazut__ORBIT.bundle");
        temp.File("SPT-Pakete/patches/aa"); 
        temp.File("SPT-Pakete/patches/2-1.json", """{"SourceClientVersion":2,"TargetClientVersion":1,"Entries":[{"Kind":"new","Blob":"aa"},{"Kind":"new","Blob":"bb"}]}""");
        var sections = new ModArchive([temp.Path]).Sections().ToDictionary(section => section.Title, section => section.Items);
        Assert.StartsWith("2 Teile", Assert.Single(sections["Vollsicherungen"]).Detail);
        Assert.Equal("Chazut/ORBIT", Assert.Single(sections["Quellcode"]).Name);
        Assert.Equal("unvollständig, 1 von 2 Teilen", Assert.Single(sections["Patches"]).Detail);
        Assert.Empty(sections["Mods"]);
    }

    [Fact]
    public void Liest_aus_allen_Ordnern_und_ersetzt_die_Mod_Seite()
    {
        using var temp = new TempFolder();
        var (first, second) = (Path.Combine(temp.Path, "a"), Path.Combine(temp.Path, "b"));
        Directory.CreateDirectory(first);
        var archive = new ModArchive([first, second]);
        Assert.False(archive.HasCatalog);
        List<ForgeMod> mods = [new(1, "Basis", null, null, 9, null, null, [V("2.0.0", "~5.0.0"), V("1.9.0", "~5.0.0")]), new(2, "Aufsatz", null, null, 5, null, null, [V("1.0.0", "~5.0.0")]), new(3, "Nicht geladen", null, null, 1, null, null, [V("1.0.0", "~5.0.0")])];
        CoreJson.Save(Path.Combine(first, "Verzeichnis", "mods-5.0.1.json"), new ArchiveCatalog("5.0.1", DateTimeOffset.Now, mods)
        {
            Needs = new() { [2] = [new ForgeDependency(1, "Basis", V("2.0.0", "~5.0.0"), false, null), new ForgeDependency(3, "Nicht geladen", V("1.0.0", "~5.0.0"), false, null)] },
            Addons = [new ForgeAddon(7, "Fika Sync", null, null, null, 1, false, [new ForgeAddonVersion(1, "1.1.0", "https://x/z", 1, null), new ForgeAddonVersion(1, "1.0.0", "https://x/z", 1, null)])],
        });
        temp.File("a/Mods/2-Aufsatz-1.0.0.zip"); temp.File("b/Mods/1-Basis-1.9.0.zip"); temp.File("b/Mods/addon7-Fika Sync-1.0.0.zip");

        Assert.Equal([1, 2], archive.Search("", "5.0.1").Select(mod => mod.Id));
        // Die Liste kennt 2.0.0, im Archiv liegt aber nur 1.9.0
        Assert.Equal("1.9.0", archive.Best(1, "5.0.1")!.Version);
        Assert.Equal("1.9.0", archive.Best(1, "5.0.0")!.Version);
        Assert.Null(archive.Best(3, "5.0.1"));
        var needs = archive.Dependencies([2], "5.0.1")[2];
        Assert.Equal("1.9.0", needs[0].Latest!.Version); Assert.Null(needs[1].Latest);
        Assert.Equal("1.0.0", Assert.Single(Assert.Single(archive.Addons(false, [1])).Versions!).Version);
        Assert.Equal("1.9.0", Assert.Single(archive.Updates([(1, "1.5.0"), (2, "1.0.0")], "5.0.1")).Recommended.Version);
        Assert.EndsWith("1-Basis-1.9.0.zip", archive.Locate("1", "1.9.0"));
    }

    [Fact]
    public void Vollstaendige_Patches_lassen_sich_ohne_Server_nutzen()
    {
        using var temp = new TempFolder();
        temp.File("SPT-Pakete/patches/aa");
        temp.File("SPT-Pakete/patches/3-2.json", """{"SourceClientVersion":3,"TargetClientVersion":2,"Entries":[{"Kind":"new","Blob":"aa"}]}""");
        temp.File("SPT-Pakete/patches/2-1.json", """{"SourceClientVersion":2,"TargetClientVersion":1,"Entries":[{"Kind":"new","Blob":"bb"}]}""");
        var patch = Assert.Single(new ModArchive([temp.Path]).Patches());
        Assert.Equal((3, 2), (patch.SourceClientVersion, patch.TargetClientVersion));
        Assert.True(Hashes.IsSha256(Path.Combine(temp.Path, "SPT-Pakete/patches/3-2.json"), patch.Document));
    }

    [Fact]
    public void Erkennt_neue_Staende_im_Quellcode()
    {
        var own = ArchiveUpdates.Refs("aaa refs/heads/main\nbbb refs/pull/1/head\nccc refs/tags/1\n");
        Assert.True(ArchiveUpdates.Refs("aaa\trefs/heads/main\nccc\trefs/tags/1\nddd\trefs/tags/1^{}\n").IsSubsetOf(own));
        Assert.False(ArchiveUpdates.Refs("eee\trefs/heads/main\n").IsSubsetOf(own));
    }

    [Fact]
    public async Task Mod_wandert_ins_Archiv_und_kommt_mit_ihren_Einstellungen_zurueck()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        var manager = new ModManager(install);
        var file = temp.Zip("mod.zip", ("user/mods/Probe/probe.dll", "x"), ("user/mods/Probe/config.json", "{\"wert\":1}"), ("BepInEx/plugins/probe.dll", "..de.test.probe.."));
        await manager.InstallArchive(file, new InstalledMod { Key = "forge:990001", ForgeId = 990001, Name = "Probe", Version = "1.0.0" }, default);
        var config = Path.Combine(install.ServerMods, "Probe", "config.json");
        File.WriteAllText(config, "{\"wert\":2}");
        // Selbst angelegt, dazu eine eigene und eine fremde Client-Einstellung
        var made = temp.File("spt/SPT_Runtime/user/mods/Probe/eigene/preset.json", "{}");
        var client = temp.File("spt/BepInEx/config/de.test.probe.cfg", "Wert = 5");
        temp.File("spt/BepInEx/config/de.test.fremd.cfg", "Wert = 1");

        var root = Path.Combine(temp.Path, "archiv");
        Directory.CreateDirectory(Path.Combine(root, "Mods"));
        File.Copy(file, Path.Combine(root, "Mods", "990001-Probe-1.0.0.zip"));
        CoreJson.Save(Path.Combine(root, "Verzeichnis", "mods-5.0.1.json"), new ArchiveCatalog("5.0.1", DateTimeOffset.Now, [new(990001, "Probe", null, null, 1, null, null, [V("1.0.0", "~5.0.0")])]));
        var archive = new ModArchive([root]);
        await manager.MoveToArchive("forge:990001", archive);
        Assert.Empty(manager.List());
        Assert.False(File.Exists(config));
        Assert.Equal(["BepInEx/config/de.test.probe.cfg", "Probe/config.json", "Probe/eigene/preset.json"], archive.Settings("990001").Select(file => file.Path).Order(StringComparer.Ordinal));
        // Wie nach einer kompletten Neuinstallation: Nur das Archiv weiß noch davon
        Directory.Delete(install.Root, true);

        ModArchive.Current = archive;
        try
        {
            var result = await manager.InstallFromArchive(990001, "5.0.1");
            Assert.Equal("1.0.0", result.Mod.Version);
            Assert.Equal("{\"wert\":2}", File.ReadAllText(config));
            Assert.True(File.Exists(made));
            Assert.Equal("Wert = 5", File.ReadAllText(client));
            await Assert.ThrowsAsync<HideoutException>(() => manager.InstallFromArchive(990002, "5.0.1"));
        }
        finally { ModArchive.Current = null; }
    }

    [Fact]
    public async Task Update_installiert_die_angezeigte_Version_trotz_veralteter_Liste()
    {
        using var temp = new TempFolder();
        var manager = new ModManager(new SptInstall(Path.Combine(temp.Path, "spt")));
        var root = Path.Combine(temp.Path, "archiv");
        Directory.CreateDirectory(Path.Combine(root, "Mods"));
        foreach (var version in new[] { "2.1.0", "2.1.1" }) File.Copy(temp.Zip($"{version}.zip", ("user/mods/Probe/probe.dll", version)), Path.Combine(root, "Mods", $"990003-Probe-{version}.zip"));
        // Die Liste im Archiv kennt das Update noch nicht
        CoreJson.Save(Path.Combine(root, "Verzeichnis", "mods-5.0.1.json"), new ArchiveCatalog("5.0.1", DateTimeOffset.Now, [new(990003, "Probe", null, null, 1, null, null, [V("2.1.0", "~5.0.0")])]));
        ModArchive.Current = new ModArchive([root]);
        try
        {
            Assert.Equal("2.1.0", (await Forge.FromArchive(() => manager.InstallFromForge(990003, "5.0.1"))).Mod.Version);
            Assert.Equal("2.1.1", (await Forge.FromArchive(() => manager.InstallFromForge(990003, "5.0.1", wanted: V("2.1.1", "~5.0.0")))).Mod.Version);
            Assert.Equal("2.1.1", Assert.Single(manager.List()).Version);
            // Eine ältere Anzeige stuft nicht zurück
            Assert.Equal("2.1.0", GitHubMods.Newer(V("2.1.0", null!), V("2.0.0", null!))!.Version);
        }
        finally { ModArchive.Current = null; }
    }

    [Fact]
    public void Ausgeblendete_Mods_bleiben_im_Verzeichnis_wenn_ihre_Datei_da_ist()
    {
        ForgeMod M(int id, string version) => new(id, "M" + id, null, null, 1, null, null, [V(version, "~5.0.0")]);
        var index = new[] { "2357", "5" }.ToLookup(id => id);
        var merged = ModArchive.WithVanished([M(5, "2.0.0"), M(6, "1.0.0")], [M(5, "1.0.0"), M(2357, "3.0.0"), M(7, "1.0.0")], index);
        Assert.Equal([5, 6, 2357], merged.Select(mod => mod.Id));
        Assert.Equal("2.0.0", merged[0].Latest!.Version);
    }

    [Fact]
    public void Alte_Fassungen_zaehlen_nur_ohne_neue()
    {
        ForgeMod M(int id, params ForgeVersion[] versions) => new(id, "M" + id, null, null, 1, null, null, [.. versions]);
        var newest = new ArchiveCatalog("5.0.1", DateTimeOffset.Now, [M(1, V("2.0.0", "~5.0.0"), V("1.5.0", "~4.1.0"))]);
        // Mod 3 kam erst nach dem Laden der neuen Liste für 5.0 heraus
        var older = new ArchiveCatalog("4.1.7", DateTimeOffset.Now, [M(1, V("2.0.0", "~5.0.0"), V("1.5.0", "~4.1.0")), M(2, V("1.0.0", "~4.1.0")), M(3, V("3.0.0", "~5.0.0"), V("2.9.0", "~4.1.0"))]);
        Assert.Equal([2], ModArchive.OnlyUnported(older, newest).Select(mod => mod.Id));

        using var temp = new TempFolder();
        CoreJson.Save(Path.Combine(temp.Path, "Verzeichnis", "mods-5.0.1.json"), newest);
        CoreJson.Save(Path.Combine(temp.Path, "Verzeichnis", "mods-4.1.7.json"), older);
        foreach (var name in new[] { "1-M1-2.0.0", "1-M1-1.5.0", "2-M2-1.0.0", "3-M3-2.9.0", "9-Fremd-1.0.0", "9-Fremd-2.0.0", "addon5-X-1.0.0", "addon5-X-2.0.0" }) temp.File($"Mods/{name}.zip");
        Assert.Equal(["1-M1-1.5.0.zip"], new ModArchive([temp.Path]).Superseded("5.0.1").Select(file => file.Name));
    }

    [Fact]
    public void Erkennt_aeltere_Ausgaben_derselben_SPT_Version()
    {
        Assert.Equal(20261227, SptBuild.Read("5.0.1-RELEASE+e29211c.20261227.e29211caea9e0fca37bba4c7ae0faf9b56fb35a0"));
        Assert.Null(SptBuild.Read("5.0.1")); Assert.Null(SptBuild.Read(null));
        Assert.True(SptBuild.IsOutdated("5.0.1", 20261227, null, null));
        Assert.False(SptBuild.IsOutdated("5.0.1", 20261228, null, null));
        // Der Server kennt eine Nachlieferung, von der dieses Programm noch nichts weiß
        Assert.True(SptBuild.IsOutdated("5.0.2", 20270105, "5.0.2", 20270106));
        Assert.False(SptBuild.IsOutdated("5.0.2", 20270107, "5.0.2", 20270106));
        Assert.False(SptBuild.IsOutdated("5.0.1", 20261228, "5.0.2", 20270106));
        Assert.False(SptBuild.IsOutdated("5.0.1", null, "5.0.1", 20261228));
    }

    [Fact]
    public void Vorabversionen_von_GitHub_gelten_bis_die_Mod_Seite_nachzieht()
    {
        static GitHubModRelease R(string tag, int day, params string[] files) => new(tag, false, new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero), "https://x", files.Select(file => new GitHubModFile(file, "https://x/" + file, 5)).ToList());
        var sain = GitHubMods.Sources.Single(source => source.Id == 791);
        var preview = GitHubMods.Pick(sain, [R("v4.5.1", 1, "SAIN.4.5.1.zip"), R("v5.0.0-rc4", 27, "SAIN.5.0.0-rc4-SPT-5.0.zip"), R("v5.0.0-rc5", 30, "SAIN.5.0.0-rc5-SPT-5.0.zip", "SAIN.5.0.0-rc5.2-SPT-4.1.zip", "SAIN.5.0.0-rc5.10-SPT-5.0.zip", "SAIN.5.0.0-rc5.2-SPT-5.0.zip")])!;
        Assert.Equal("5.0.0-rc5.10", preview.Version.Version);
        Assert.Null(GitHubMods.Pick(sain, [R("v4.5.1", 1, "SAIN.4.5.1.zip")]));
        Assert.Null(GitHubMods.Pick(GitHubMods.Sources.Single(source => source.Id == 2097), [R("2.1.1", 27, "abps.zip")]));

        ForgeMod M(params ForgeVersion[] versions) => new(791, "SAIN", null, null, 1, null, null, [.. versions]);
        Assert.Equal("5.0.0-rc5.10", ModArchive.Fit(GitHubMods.Merge([], [preview], "5.0.1", [M(V("4.5.1", "~4.1.3"))]).Single(), "5.0.1")!.Version);
        Assert.Equal("5.0.0", ModArchive.Fit(GitHubMods.Merge([M(V("5.0.0", "~5.0.0"))], [preview], "5.0.1").Single(), "5.0.1")!.Version);
        Assert.Empty(GitHubMods.Merge([], [preview], "4.1.7", [M(V("4.5.1", "~4.1.3"))]));
    }

    [Fact]
    public void Archivierte_Vorabversion_ist_mit_Abhaengigkeiten_installierbar()
    {
        using var temp = new TempFolder();
        CoreJson.Save(Path.Combine(temp.Path, "Verzeichnis", "mods-5.0.1.json"), new ArchiveCatalog("5.0.1", DateTimeOffset.Now, [new(902, "BigBrain", null, null, 9, null, null, [V("2.0.0", "~5.0.0")])]));
        CoreJson.Save(Path.Combine(temp.Path, "Verzeichnis", "mods-4.1.7.json"), new ArchiveCatalog("4.1.7", DateTimeOffset.Now, [new(791, "SAIN", null, null, 5, null, null, [V("4.5.1", "~4.1.3")])]));
        CoreJson.Save(Path.Combine(temp.Path, "Verzeichnis", "vorab.json"), new PreviewList(DateTimeOffset.Now, [new(791, "SAIN", new ForgeVersion(0, "5.0.0-rc5.2", "https://x/y", "~5.0.0", 5, null, null), [902], "https://x")]));
        temp.File("Mods/791-SAIN-5.0.0-rc5.2.zip"); temp.File("Mods/791-SAIN-4.5.1.zip"); temp.File("Mods/902-BigBrain-2.0.0.7z");
        var archive = new ModArchive([temp.Path]);
        Assert.Equal("5.0.0-rc5.2", archive.Best(791, "5.0.1")!.Version);
        Assert.Equal("2.0.0", Assert.Single(archive.Dependencies([791], "5.0.1")[791]).Latest!.Version);
        Assert.Equal(["791-SAIN-4.5.1.zip"], archive.Superseded("5.0.1").Select(file => file.Name));
    }

    [Theory]
    // installiert, Mod-Seite, GitHub, erwartetes Update
    [InlineData("5.0.0-rc5.2", null, "5.0.0-rc6", "5.0.0-rc6")]
    [InlineData("5.0.0-rc5.2", null, "5.0.0-rc5.2", null)]
    [InlineData("5.0.0-rc5.2", "5.0.0", "5.0.0-rc6", "5.0.0")]
    [InlineData("5.0.0-rc5.2", "5.0.1", "5.0.0-rc6", "5.0.1")]
    [InlineData("5.0.0-rc5.2", "5.0.0-rc6", "5.0.0-rc7", "5.0.0-rc6")]
    [InlineData("5.0.0-rc5.2", "5.0.0-rc5", "5.0.0-rc5.2", null)]
    [InlineData("5.0.0-rc9", null, "5.0.0-rc10", "5.0.0-rc10")]
    [InlineData("5.0.0", "5.0.0", "5.0.0-rc6", null)]
    [InlineData("5.0.0", "5.0.0", "5.1.0-rc1", null)]
    [InlineData("4.0.1", "4.0.1", "4.0.1", null)]
    [InlineData("4.0.1", null, null, null)]
    public void Wechselt_von_GitHub_zur_Mod_Seite(string installed, string? official, string? github, string? expected)
    {
        var preview = github is null ? null : new ModPreview(791, "SAIN", new ForgeVersion(0, github, "https://x/y", "~5.0.0", 5, null, null), [], "https://x");
        Assert.Equal(expected, GitHubMods.Next(installed, official is null ? null : V(official, "~5.0.0"), preview)?.Version);
    }
}
