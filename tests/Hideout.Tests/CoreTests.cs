using System.IO.Compression;
using Hideout.Core;

namespace Hideout.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("hideout-test-").FullName;
    public string File(string relative, string content = "x")
    {
        var path = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }
    public string Zip(string name, params (string Path, string Content)[] files)
    {
        var path = System.IO.Path.Combine(Path, name);
        System.IO.File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files) { using var writer = new StreamWriter(zip.CreateEntry(entry).Open()); writer.Write(content); }
        return path;
    }
    public void Dispose() => Directory.Delete(Path, true);
}

public class SafetyTests
{
    [Theory]
    [InlineData("../boese.dll"), InlineData("a/../../boese.dll"), InlineData(@"..\boese.dll"), InlineData("/etc/passwd"), InlineData("C:/Windows/x"), InlineData("a/./b"), InlineData("")]
    public void Ausbruch_aus_dem_Zielordner_wird_verhindert(string path) => Assert.Throws<HideoutException>(() => SafePath.Combine(System.IO.Path.GetTempPath(), path));

    [Fact]
    public void Einladung_uebersteht_Zeilenumbrueche_und_lehnt_Unsinn_ab()
    {
        var invite = new Invite("Testserver", "https://10.0.0.5:6969", "ABC", new string('A', 64));
        var code = invite.Encode();
        Assert.Equal(invite, Invite.Decode("  " + code.Insert(20, "\r\n ") + "\n"));
        foreach (var bad in new[] { "", null, "HC1-", "HC1-!!!", code[..^9], new Invite("x", "http://1.2.3.4", "k", new string('A', 64)).Encode() }) Assert.Throws<HideoutException>(() => Invite.Decode(bad));
    }
}

public class RouteTests
{
    private static SptPatch P(int from, int to) => new(from, to, "", []);

    [Fact]
    public void Findet_den_kuerzesten_Weg() => Assert.Equal([3, 1], ReleaseService.Route([P(3, 2), P(2, 1), P(3, 1), P(1, 0)], 3, 0).Select(p => p.SourceClientVersion));

    [Fact]
    public void Erklaert_warum_es_nicht_geht()
    {
        Assert.Empty(ReleaseService.Route([], 5, 5));
        Assert.Contains("älter", Assert.Throws<OutdatedGameException>(() => ReleaseService.Route([P(9, 5)], 4, 5)).Message);
        Assert.Contains("nicht aktuell", Assert.Throws<OutdatedGameException>(() => ReleaseService.Route([P(9, 5)], 7, 5)).Message);
        Assert.Contains("noch keinen Patch", Assert.Throws<HideoutException>(() => ReleaseService.Route([P(9, 5)], 10, 5)).Message);
    }
}

public class GameUpdateTests
{
    private const string State = "2024.10.20 18:00:00 [DEBUG] Update state changed. eft.live: ";

    [Fact]
    public void Launcher_Log_zeigt_die_laufende_Arbeit()
    {
        Assert.Null(GameUpdater.LauncherPhase([]));
        Assert.Contains("lädt", GameUpdater.LauncherPhase([State + "CheckingForUpdate -> Idle", State + "Idle -> DownloadingUpdate", "(DWN1) Channel released"]));
        Assert.Null(GameUpdater.LauncherPhase([State + "Idle -> DownloadingUpdate", State + "ConsistencyChecking -> Idle"]));
        Assert.Null(GameUpdater.LauncherPhase([State + "Idle -> DownloadingUpdate", "[DEBUG] Launcher installation location: C:\\x"]));
    }

    [Fact]
    public void Steam_blockiert_nur_waehrend_der_Arbeit()
    {
        Assert.False(GameUpdater.SteamBusy(4)); Assert.False(GameUpdater.SteamBusy(6));
        Assert.True(GameUpdater.SteamBusy(1026)); Assert.True(GameUpdater.SteamBusy(0x100000 | 2));
    }

    [Fact]
    public void Wartet_bis_die_Dateien_zur_Ruhe_kommen()
    {
        var (timer, now) = (new QuietTimer(TimeSpan.FromSeconds(60)), DateTimeOffset.UnixEpoch);
        Assert.False(timer.Settled((1, 5L), now));
        Assert.False(timer.Settled((2, 5L), now.AddSeconds(50)));
        Assert.False(timer.Settled((2, 5L), now.AddSeconds(100)));
        Assert.True(timer.Settled((2, 5L), now.AddSeconds(110)));
        timer.Reset();
        Assert.False(timer.Settled((2, 5L), now.AddSeconds(500)));
    }

    [Fact]
    public async Task Fremde_Signatur_wird_abgelehnt()
    {
        if (!OperatingSystem.IsWindows()) return;
        var signed = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "coreclr.dll");
        Assert.True(await SystemSetup.SignedBy(signed, "Microsoft Corporation"));
        Assert.False(await SystemSetup.SignedBy(signed, "BATTLESTATE GAMES LIMITED"));
        using var temp = new TempFolder();
        temp.File("x.exe");
        Assert.False(await SystemSetup.SignedBy(Path.Combine(temp.Path, "x.exe"), "Microsoft Corporation"));
    }

    [Fact]
    public void Nimmt_das_EFT_das_sich_patchen_laesst()
    {
        GameInstall old = new("a", 4, "", ""), current = new("b", 9, "", "");
        List<SptPatch> patches = [new(9, 5, "", [])];
        Assert.Equal((current, null), GameUpdater.Pick([old, current], patches, 5));
        Assert.IsType<OutdatedGameException>(GameUpdater.Pick([old], patches, 5).Problem);
        Assert.Null(GameUpdater.Pick([], patches, 5).Game);
    }

    [Fact]
    public void Zielordner_nimmt_das_freieste_Laufwerk()
    {
        List<(string, long)> drives = [("C", 1), ("D", 3), ("E", 2)];
        string At(string drive) => Path.Combine(drive, "Games", "SPT-5");
        Assert.Equal(At("D"), SptInstaller.SuggestTarget(drives, _ => false, _ => false));
        Assert.Equal(At("D") + "-2", SptInstaller.SuggestTarget(drives, _ => false, folder => folder == At("D")));
        Assert.Equal(At("C"), SptInstaller.SuggestTarget(drives, folder => folder == At("C"), _ => true));
    }
}

public class PatchTests
{
    [Fact]
    public void Patch_aendert_ergaenzt_und_loescht_Dateien()
    {
        using var temp = new TempFolder();
        var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(temp.Path, "game/data"));
        File.Copy(Path.Combine(fixtures, "old.txt"), Path.Combine(temp.Path, "game/data/a.dat"));
        File.Copy(Path.Combine(fixtures, "old.txt"), Path.Combine(temp.Path, "game/data/b.dat"));
        temp.File("game/weg.txt");
        var bundle = Path.Combine(temp.Path, "bundle");
        using (var zip = ZipFile.Open(bundle, ZipArchiveMode.Create)) { zip.CreateEntryFromFile(Path.Combine(fixtures, "text.delta"), "data/b.dat.delta"); using var writer = new StreamWriter(zip.CreateEntry("neu/klein.txt.new").Open()); writer.Write("klein"); }
        using (var gzip = new GZipStream(File.Create(Path.Combine(temp.Path, "blob")), CompressionMode.Compress)) gzip.Write("gross"u8);
        var document = new PatchDocument(2, 1, [new("data/a.dat", "delta", "delta", 1), new(null, "bundle", "bundle", 1), new("gross.txt", "new", "blob", 1), new("weg.txt", "del", null, null)]);

        SptInstaller.ApplyPatch(Path.Combine(temp.Path, "game"), document, blob => blob == "delta" ? Path.Combine(fixtures, "text.delta") : Path.Combine(temp.Path, blob), null, default);

        var expected = File.ReadAllBytes(Path.Combine(fixtures, "new.txt"));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(temp.Path, "game/data/a.dat")));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(temp.Path, "game/data/b.dat")));
        Assert.Equal("gross", File.ReadAllText(Path.Combine(temp.Path, "game/gross.txt")));
        Assert.Equal("klein", File.ReadAllText(Path.Combine(temp.Path, "game/neu/klein.txt")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "game/weg.txt")));
    }

    [Fact]
    public void Falsches_Original_wird_erkannt()
    {
        using var temp = new TempFolder();
        temp.File("a.dat", "etwas völlig anderes");
        Assert.Throws<HideoutException>(() => SptInstaller.ApplyPatch(temp.Path, new PatchDocument(2, 1, [new("a.dat", "delta", "d", 1)]), _ => Path.Combine(AppContext.BaseDirectory, "fixtures/text.delta"), null, default));
        Assert.Equal("etwas völlig anderes", File.ReadAllText(Path.Combine(temp.Path, "a.dat")));
    }
}

public class GameTests
{
    [Fact]
    public void Platzhalter_gelten_nicht_als_EFT()
    {
        using var temp = new TempFolder();
        foreach (var file in new[] { "EscapeFromTarkov.exe", "UnityPlayer.dll", "Uninstall.exe", "EscapeFromTarkov_Data/x" }) temp.File(file);
        temp.File("ConsistencyInfo", """{"Version":"1.3.5.1.49322"}""");
        Assert.Null(GameLocator.Inspect(temp.Path, "Test"));
        File.WriteAllBytes(Path.Combine(temp.Path, "EscapeFromTarkov.exe"), new byte[200_000]);
        File.WriteAllBytes(Path.Combine(temp.Path, "UnityPlayer.dll"), new byte[2_000_000]);
        Assert.Equal(49322, GameLocator.Inspect(temp.Path, "Test")!.Build);
    }

    [Fact]
    public void Installation_nie_ins_Original()
    {
        using var temp = new TempFolder();
        var release = new SptRelease("5.0", "1", null, null, true, []);
        var game = new GameInstall(Path.Combine(temp.Path, "EFT"), 1, "1", "Test");
        foreach (var target in new[] { "EFT", "EFT/SPT", "." }) Assert.Contains("Original", Assert.Throws<HideoutException>(() => SptInstaller.CheckTarget(new InstallRequest(Path.Combine(temp.Path, target), release, game))).Message);
        temp.File("voll/datei");
        Assert.Contains("nicht leer", Assert.Throws<HideoutException>(() => SptInstaller.CheckTarget(new InstallRequest(Path.Combine(temp.Path, "voll"), release, null))).Message);
    }
}

public class ClientMarkerTests
{
    [Fact]
    public void Markerdateien_werden_idempotent_angelegt_und_nicht_ueberschrieben()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "marker");
        var echte = Path.Combine(dir, "ConsistencyInfo");
        Directory.CreateDirectory(dir);
        File.WriteAllText(echte, "ECHTE DATEI");
        ClientMarker.EnsureFiles(dir);
        ClientMarker.EnsureFiles(dir);
        foreach (var file in ClientMarker.Files) Assert.True(File.Exists(Path.Combine(dir, file)), file);
        Assert.True(File.Exists(Path.Combine(dir, ClientMarker.ManifestName)));
        Assert.Equal("ECHTE DATEI", File.ReadAllText(echte));
        Assert.True(ClientMarker.IsOwnPlaceholder(Path.Combine(dir, "Uninstall.exe")));
        Assert.False(ClientMarker.IsOwnPlaceholder(echte));
    }

    [Fact]
    public void Erkennt_die_Zustaende_ohne_Registry()
    {
        using var temp = new TempFolder();
        var install = Path.Combine(temp.Path, "spt");
        Directory.CreateDirectory(install);
        Assert.Equal(ClientMarkerKind.Missing, ClientMarker.Inspect(install, "").Kind); // "" = kein Eintrag, ohne die echte Registry zu lesen
        Assert.Equal(ClientMarkerKind.Danger, ClientMarker.Inspect(install, install).Kind);
        Assert.Equal(ClientMarkerKind.Danger, ClientMarker.Inspect(install, Path.Combine(install, "nested")).Kind);
        var marker = Path.Combine(temp.Path, "marker");
        Assert.Equal(ClientMarkerKind.Incomplete, ClientMarker.Inspect(install, marker).Kind);
        ClientMarker.EnsureFiles(marker);
        Assert.Equal(ClientMarkerKind.Marker, ClientMarker.Inspect(install, marker).Kind);
        File.Delete(Path.Combine(marker, "build"));
        var incomplete = ClientMarker.Inspect(install, marker);
        Assert.Equal(ClientMarkerKind.Incomplete, incomplete.Kind);
        Assert.Equal(["build"], incomplete.MissingFiles);
        ClientMarker.EnsureFiles(marker);
        Directory.CreateDirectory(Path.Combine(marker, "EscapeFromTarkov_Data"));
        Assert.Equal(ClientMarkerKind.Official, ClientMarker.Inspect(install, marker).Kind);
    }

    [Fact]
    public void Entfernen_loescht_nur_eigene_Platzhalter()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "marker");
        ClientMarker.EnsureFiles(dir);
        var fremd = Path.Combine(dir, "fremd.txt"); File.WriteAllText(fremd, "fremd");
        var gross = Path.Combine(dir, "gross.dll"); File.WriteAllBytes(gross, new byte[(4 << 10) + 1]);
        Assert.Equal(7, ClientMarker.StripOwnPlaceholders(dir)); // 6 Dateien + Manifest
        Assert.True(File.Exists(fremd) && File.Exists(gross));
    }

    [Fact]
    public void Ueberlappung_beinhaltet_gleich_und_drin()
    {
        Assert.True(ClientMarker.Overlaps(@"C:\\Games\\SPT", @"C:\\Games\\SPT"));
        Assert.True(ClientMarker.Overlaps(@"C:\\Games\\SPT", @"C:\\Games\\SPT\\user"));
        Assert.True(ClientMarker.Overlaps(@"C:\\Games", @"C:\\Games\\SPT"));
        Assert.False(ClientMarker.Overlaps(@"C:\\Games\\SPT", @"C:\\Games\\SPT-2"));
        Assert.False(ClientMarker.Overlaps(@"C:\\Games\\SPT", @"D:\\Games\\SPT"));
    }
}

public class ModTests
{
    [Theory]
    [InlineData("BepInEx/plugins/A/a.dll", ModArea.Client, "BepInEx/plugins/A/a.dll"), InlineData("Mod v1/bepinex/plugins/a.dll", ModArea.Client, "BepInEx/plugins/a.dll")]
    [InlineData("SPT_Runtime/user/mods/x/x.dll", ModArea.Server, "x/x.dll"), InlineData("SPT/user/mods/x/config/a.json", ModArea.Server, "x/config/a.json"), InlineData("user/mods/x/x.dll", ModArea.Server, "x/x.dll")]
    public void Archivpfade_werden_zugeordnet(string entry, ModArea area, string path) => Assert.Equal((area, path), ModManager.Classify(entry)!.Value);

    [Theory, InlineData("README.md"), InlineData("user/mods/datei.txt"), InlineData("plugin.dll")]
    public void Beiwerk_wird_uebersprungen(string entry) => Assert.Null(ModManager.Classify(entry));

    [Fact]
    public async Task Lebenslauf_einer_Mod()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        var manager = new ModManager(install);
        string Server(string path) => Path.Combine(install.ServerMods, path);
        var client = Path.Combine(install.SyncRoot, "BepInEx/plugins/M/m.dll");

        await manager.InstallLocal(temp.Zip("M.zip", ("SPT_Runtime/user/mods/M/m.dll", "1"), ("SPT_Runtime/user/mods/M/config.json", "alt"), ("SPT_Runtime/user/mods/M/alt.dll", "1"), ("BepInEx/plugins/M/m.dll", "1")));
        Assert.True(File.Exists(client));
        File.WriteAllText(Server("M/config.json"), "von Hand");

        var update = await manager.InstallLocal(temp.Zip("M.zip", ("SPT_Runtime/user/mods/M/m.dll", "2"), ("SPT_Runtime/user/mods/M/config.json", "neu"), ("BepInEx/plugins/M/m.dll", "2")));
        Assert.Equal(["M/config.json"], update.KeptConfigs);
        Assert.Equal(("von Hand", "neu", "2"), (File.ReadAllText(Server("M/config.json")), File.ReadAllText(Server("M/config.json.neu")), File.ReadAllText(Server("M/m.dll"))));
        Assert.False(File.Exists(Server("M/alt.dll")));

        // Auch ein zweites Update darf die eigene Einstellung nicht überschreiben
        await manager.InstallLocal(temp.Zip("M.zip", ("SPT_Runtime/user/mods/M/m.dll", "3"), ("SPT_Runtime/user/mods/M/config.json", "neuer"), ("BepInEx/plugins/M/m.dll", "3")));
        Assert.Equal("von Hand", File.ReadAllText(Server("M/config.json")));

        var key = manager.List().Single().Key;
        manager.SetEnabled(key, false);
        Assert.False(File.Exists(client) || File.Exists(Server("M/m.dll")));
        manager.SetEnabled(key, true);
        Assert.Equal(("3", "von Hand"), (File.ReadAllText(client), File.ReadAllText(Server("M/config.json"))));

        manager.Remove(key);
        Assert.Empty(manager.List());
        Assert.False(File.Exists(client));
    }

    [Fact]
    public async Task Selbst_angelegte_Dateien_lassen_keinen_Ordner_ohne_DLL_zurueck()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        var manager = new ModManager(install);
        var folder = Path.Combine(install.ServerMods, "M");
        var archive = temp.Zip("M.zip", ("SPT_Runtime/user/mods/M/m.dll", "1"), ("SPT_Runtime/user/mods/M/namen/a.json", "1"));
        await manager.InstallLocal(archive);
        var key = manager.List().Single().Key;
        void Started() { File.WriteAllText(Path.Combine(folder, "config.json"), "eigene"); File.WriteAllText(Path.Combine(folder, "namen", "alle.json"), "erzeugt"); }
        string Read(string file) => File.ReadAllText(Path.Combine(folder, file));

        Started();
        manager.SetEnabled(key, false);
        Assert.False(Directory.Exists(folder));
        manager.SetEnabled(key, true);
        Assert.Equal(("1", "eigene", "erzeugt"), (Read("m.dll"), Read("config.json"), Read("namen/alle.json")));

        manager.Remove(key);
        Assert.False(Directory.Exists(folder));
        await manager.InstallLocal(archive);
        Assert.Equal(("1", "eigene", "erzeugt"), (Read("m.dll"), Read("config.json"), Read("namen/alle.json")));

        // Teilen sich zwei Mods den Ordner, bleibt alles, bis auch die zweite geht
        await manager.InstallLocal(temp.Zip("N.zip", ("SPT_Runtime/user/mods/M/daten.json", "n")));
        manager.Remove(key);
        Assert.Equal(("n", "eigene"), (Read("daten.json"), Read("config.json")));
        manager.Remove(manager.List().Single().Key);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Ausgetauschte_Datei_trotz_veralteter_Groesse()
    {
        using var temp = new TempFolder();
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        var link = $"http://localhost:{((System.Net.IPEndPoint)free.LocalEndpoint).Port}/";
        free.Stop();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(link);
        server.Start();
        var (body, requests) = (File.ReadAllBytes(temp.Zip("Neu.zip", ("BepInEx/plugins/neu.dll", "neu"))), 0);
        var good = body;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.HttpListenerContext context;
                try { context = await server.GetContextAsync(); } catch (Exception) { return; }
                requests++;
                context.Response.ContentLength64 = body.Length;
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
        });
        var file = Path.Combine(temp.Path, "cache", "mod.archive");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "alter Stand");
        File.WriteAllText(file + ".part", "Rest der alten Datei");
        Task Fetch(long? size, DateTimeOffset? updated = null) => ModManager.Fetch(file, link, size, updated, null, "Mod laden", TestContext.Current.CancellationToken);

        // Beim allerersten Mal fehlt auch der Ordner
        var fresh = Path.Combine(temp.Path, "neu", "mods", "mod.archive");
        await ModManager.Fetch(fresh, link, null, null, null, "Mod laden", TestContext.Current.CancellationToken);
        Assert.True(File.Exists(fresh));
        requests = 0;

        await Fetch(good.Length + 67);
        await Fetch(good.Length + 67);
        Assert.Equal(good, File.ReadAllBytes(file));
        Assert.Equal(1, requests);
        // Seit dem Laden auf der Mod-Seite geändert: Der Zwischenspeicher zählt nicht mehr, auch bei gleicher Größe
        await Fetch(good.Length, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(1, requests);
        await Fetch(good.Length, DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(2, requests);

        // Eine Fehlerseite ist kein Archiv, auch wenn sie vollständig ankommt
        body = "<html>Fehler</html>"u8.ToArray();
        Assert.Contains("beschädigt", (await Assert.ThrowsAsync<HideoutException>(() => Fetch(5))).Message);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Hotfix_ohne_neue_Versionsnummer()
    {
        var now = DateTimeOffset.UtcNow;
        var own = new InstalledMod { Installed = now, ArchiveSize = 100 };
        Assert.True(ModManager.IsReplaced(own, 100, new RemoteFile(90, null)));
        Assert.True(ModManager.IsReplaced(own, 100, new RemoteFile(100, now.AddHours(1))));
        Assert.False(ModManager.IsReplaced(own, 90, new RemoteFile(100, now.AddHours(-1))));
        // Ohne Auskunft des Anbieters bleibt nur die Angabe der Mod-Seite
        Assert.True(ModManager.IsReplaced(own, 90, null));
        Assert.False(ModManager.IsReplaced(own, 100, null));
        Assert.False(ModManager.IsReplaced(own with { ArchiveSize = null }, 90, null));
    }

    [Fact]
    public async Task Fremde_Dateien_und_boese_Archive_werden_abgelehnt()
    {
        using var temp = new TempFolder();
        var manager = new ModManager(new SptInstall(Path.Combine(temp.Path, "spt")));
        await manager.InstallLocal(temp.Zip("A.zip", ("BepInEx/plugins/gleich.dll", "a")));
        Assert.Contains("überschreibt", (await Assert.ThrowsAsync<HideoutException>(() => manager.InstallLocal(temp.Zip("B.zip", ("BepInEx/plugins/gleich.dll", "b"))))).Message);
        await Assert.ThrowsAsync<HideoutException>(() => manager.InstallLocal(temp.Zip("C.zip", ("BepInEx/../../../boese.dll", "b"))));
        await Assert.ThrowsAsync<HideoutException>(() => manager.InstallLocal(temp.Zip("D.zip", ("nur-readme.txt", "b"))));
        Assert.Single(manager.List());
    }

    [Theory]
    [InlineData("1.500.1", "1.500.1", true), InlineData("1.500.1", "1.500.0", false), InlineData("1.21.0", "1.21", true)]
    [InlineData("1.0.9", "~1.0.0", true), InlineData("1.1.0", "~1.0.0", false), InlineData("1.9.0", "~1.0", true), InlineData("2.0.0", "~1.0", false), InlineData("1.9.0", "~1", true), InlineData("2.0.0", "~1", false)]
    [InlineData("2.0.0", ">=1.0.3", true), InlineData("1.0.2", ">=1.0.3", false), InlineData("1.5.0", ">=1.0 <2.0", true), InlineData("2.0.0", ">=1.0, <2.0", false), InlineData("3.0.0", "~1.0 || ^3.0", true)]
    [InlineData("0.3.0", "^0.2.1", false), InlineData("0.2.9", "^0.2.1", true), InlineData("1.4.7", "1.4.*", true), InlineData("1.5.0", "1.4.*", false), InlineData("1.0.0", null, true), InlineData("1.0.0", "unsinn", false)]
    public void Versionsangaben(string version, string? range, bool fits) => Assert.Equal(fits, VersionRange.Matches(version, range));

    [Fact]
    public void Addon_nimmt_die_neueste_passende_Version()
    {
        ForgeAddonVersion Version(string version, string range) => new(1, version, "", null, range);
        var addon = new ForgeAddon(247, "That's Lit_fika", null, null, null, 3450, false, [Version("1.9.0", "~1.0.0"), Version("1.10.0", "~1.0.0"), Version("2.0.0", "2.0.0")]);
        Assert.Equal(("1.10.0", "2.0.0", null), (addon.Best("1.0.5")?.Version, addon.Best("2.0.0")?.Version, addon.Best("3.0.0")?.Version));
        Assert.True(addon.ForFika);
        Assert.False((addon with { ModId = 2326 }).ForFika);
    }

    [Fact]
    public void Abhaengigkeiten_werden_je_Mod_samt_Unterebenen_gelesen()
    {
        using var json = System.Text.Json.JsonDocument.Parse("""{"791:4.5.1":[{"id":902,"name":"BigBrain","latest_compatible_version":null,"conflict":true,"dependencies":[{"id":5,"name":"Tief","conflict":false,"dependencies":[]}]}],"812:1.0.0":[]}""");
        var needs = Forge.ReadDependencies(json.RootElement);
        Assert.Equal([902, 5], needs[791].Select(need => need.Id));
        Assert.True(needs[791][0].Conflict);
        Assert.Empty(needs[812]);
    }

    [Fact]
    public async Task Addon_folgt_seiner_Mod()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        var manager = new ModManager(install);
        var sync = Path.Combine(install.SyncRoot, "BepInEx/plugins/T/Sync.dll");
        Task Mod(string version) => manager.InstallArchive(temp.Zip("T.zip", ("BepInEx/plugins/T/Core.dll", version), ("BepInEx/plugins/T/LICENSE", "Mod")), new InstalledMod { Key = "forge:1", ForgeId = 1, Name = "T", Version = version }, default);
        Task Addon(string version) => manager.InstallArchive(temp.Zip("S.zip", ("BepInEx/plugins/T/Sync.dll", version), ("BepInEx/plugins/T/LICENSE", "Addon")), new InstalledMod { Key = "addon:2", AddonId = 2, ParentId = 1, Name = "S", Version = version, ModConstraint = version }, default);
        InstalledMod Now() => manager.List().Single(mod => mod.AddonId == 2);
        await Mod("1.0.0"); await Addon("1.0.0");
        Assert.Equal("Mod", File.ReadAllText(Path.Combine(install.SyncRoot, "BepInEx/plugins/T/LICENSE")));

        manager.SetEnabled("forge:1", false);
        Assert.False(File.Exists(sync));
        Assert.True(Now().AutoOff);
        Assert.Throws<HideoutException>(() => manager.SetEnabled("addon:2", true));
        manager.SetEnabled("forge:1", true);
        Assert.True(File.Exists(sync) && Now() is { Enabled: true, AutoOff: false });

        // Selbst abgeschaltet bleibt abgeschaltet
        manager.SetEnabled("addon:2", false);
        manager.SetEnabled("forge:1", false); manager.SetEnabled("forge:1", true);
        Assert.False(Now().Enabled);
        manager.SetEnabled("addon:2", true);

        // Ohne passende Version geht das Addon aus und mit der passenden wieder an
        await Mod("2.0.0");
        Assert.Single(manager.ParkUnfit(1));
        Assert.True(Now().AutoOff && !File.Exists(sync));
        Assert.Throws<HideoutException>(() => manager.SetEnabled("addon:2", true));
        await Addon("2.0.0");
        Assert.True(Now() is { Enabled: true, AutoOff: false } && File.ReadAllText(sync) == "2.0.0");
        Assert.Empty(manager.ParkUnfit(1));

        manager.Remove("forge:1");
        Assert.Empty(manager.List());
        Assert.False(File.Exists(sync));
    }
}

public class ConfigTests
{
    [Fact]
    public void Fika_behaelt_unbekannte_Felder()
    {
        using var temp = new TempFolder();
        var path = temp.File("fika.jsonc", """{ /* Kommentar */ "client": { "friendlyFire": false, "useBtr": true, }, "server": { "apiKey": "geheim" } }""");
        Assert.False(FikaConfigFile.Load(path).FriendlyFire);
        FikaConfigFile.Save(path, new FikaOptions { Port = 7000 });
        var text = File.ReadAllText(path);
        Assert.Contains("geheim", text); Assert.Contains("useBtr", text);
        Assert.Equal((true, 7000, false), (FikaConfigFile.Load(path).FriendlyFire, FikaConfigFile.Load(path).Port, FikaConfigFile.Load(path).Transits));
    }

    [Fact]
    public void Launcher_bekommt_den_Server_genau_einmal()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(temp.Path);
        var path = temp.File("SPT_Runtime/user/Launcher/LauncherSettings.json", """{"Language":"de","Servers":[{"Name":"Lokal","IpAddress":"127.0.0.1:6969","ServerId":"x"}]}""");
        LauncherConfig.SetServer(install, "Wir", "10.0.0.5:6969", false);
        LauncherConfig.SetServer(install, "Wir", "10.0.0.6:6969", false);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(["10.0.0.6:6969", "127.0.0.1:6969"], json.RootElement.GetProperty("Servers").EnumerateArray().Select(s => s.GetProperty("IpAddress").GetString()));
        Assert.Equal("de", json.RootElement.GetProperty("Language").GetString());
    }

    [Fact]
    public async Task Backup_und_Wiederherstellung()
    {
        using var temp = new TempFolder();
        var install = new SptInstall(Path.Combine(temp.Path, "spt"));
        temp.File("spt/SPT_Runtime/user/profiles/a.json", "gut");
        temp.File("spt/SPT_Runtime/user/mods/HideoutControl/data/raids/1.json", "raid");
        temp.File("spt/SPT_Runtime/user/mods/X/x.dll", "gross");
        var backups = new BackupService(install, Path.Combine(temp.Path, "backups"), 5);
        var backup = await backups.Create("Test");
        using (var zip = ZipFile.OpenRead(backup.Path)) Assert.Equal(2, zip.Entries.Count);
        temp.File("spt/SPT_Runtime/user/profiles/a.json", "kaputt"); temp.File("spt/SPT_Runtime/user/profiles/b.json", "spaeter");
        await backups.Restore(backup, true);
        Assert.Equal("gut", File.ReadAllText(Path.Combine(install.Profiles, "a.json")));
        Assert.False(File.Exists(Path.Combine(install.Profiles, "b.json")));
        Assert.Equal(2, backups.List().Count);
    }
}

public class VersionTests
{
    private static SptRelease R(string version) => new(version[..3], "1", null, null, true, [new("Main", $"https://x/SPT-{version}-1-abc.7z", null, "h", null)]);

    [Fact]
    public void Empfiehlt_die_neueste_spielbare_Version()
    {
        var list = SptVersions.Build([R("4.1.7"), R("5.0.1"), R("5.1.0"), R("5.0.0")], new Dictionary<string, bool?> { ["5.0.1"] = true, ["5.0.0"] = true });
        Assert.Equal(["5.1.0", "5.0.1", "5.0.0"], list.Select(choice => choice.Version));
        Assert.Equal("5.0.1", SptVersions.Pick(list, null).Version);
        Assert.Equal("5.0.0", SptVersions.Pick(list, "5.0.0").Version);
        Assert.Equal("5.0.1", SptVersions.Pick(list, "5.0.7").Version);
        Assert.Contains("neuere Version von Hideout Control", Assert.Throws<HideoutException>(() => SptVersions.Pick(list, "5.1.0")).Message);
        Assert.Throws<HideoutException>(() => SptVersions.Pick(list, "4.1.7"));
    }

    [Fact]
    public void Auswahl_enthaelt_die_installierte_Version_auch_wenn_SPT_sie_nicht_mehr_anbietet()
    {
        Assert.Equal(["5.0.1 · neu", "5.0.0 · installiert", "4.1.7"], SptVersions.Options(["5.0.1", "4.1.7"], "5.0.0").Select(option => option.ToString()));
        Assert.Equal(["5.0.1 · installiert", "4.1.7"], SptVersions.Options(["5.0.1", "4.1.7"], "5.0.1").Select(option => option.ToString()));
        Assert.Equal(["5.0.1", "4.1.7"], SptVersions.Options(["5.0.1", "4.1.7"], null).Select(option => option.ToString()));
        // „?“ steht für eine unvollständige Installation
        Assert.Equal(["5.0.1"], SptVersions.Options(["5.0.1"], "?").Select(option => option.ToString()));
    }

    [Fact]
    public void Ohne_Fika_keine_Empfehlung_unbekannt_blockiert_nicht()
    {
        var missing = SptVersions.Build([R("5.0.1"), R("5.0.0")], new Dictionary<string, bool?> { ["5.0.1"] = false, ["5.0.0"] = true });
        Assert.Equal("5.0.0", SptVersions.Pick(missing, null).Version);
        Assert.Contains("Fika", Assert.Throws<HideoutException>(() => SptVersions.Pick(missing, "5.0.1")).Message);
        Assert.Equal("5.0.1", SptVersions.Pick(SptVersions.Build([R("5.0.1")], new Dictionary<string, bool?>()), null).Version);
        Assert.Throws<HideoutException>(() => SptVersions.Pick([], null));
    }
}

public class PlannerTests
{
    private static SptRelease Release(string version, string build) => new(version[..3], build, null, null, true, [new("Main", $"https://x/SPT-{version}-{build}-abc.7z", null, "h", null)]);
    private static InstalledMod Mod(int? id, string name) => new() { Key = name, ForgeId = id, Name = name };

    [Fact]
    public void Kleines_Update_laeuft_direkt_grosses_daneben()
    {
        Assert.True(UpdatePlanner.Build(("5.0.0", "1.3.5.1.48982"), Release("5.0.1", "48982"), null, false, [], [], []).InPlace);
        var big = UpdatePlanner.Build(("5.0.0", "1.3.5.1.48982"), Release("5.1.0", "50000"), new GameInstall("x", 50000, "", ""), true, [], [], []);
        Assert.False(big.InPlace); Assert.True(big.CanRun);
        Assert.True(UpdatePlanner.Build(("5.0.0", "1.3.5.1.48982"), Release("5.1.0", "50000"), new GameInstall("x", 48982, "", ""), true, [], [], []).CanRun);
        Assert.False(UpdatePlanner.Build(("5.0.0", "1.3.5.1.48982"), Release("4.1.7", "40743"), null, false, [], [], []).CanRun);
    }

    [Fact]
    public void Fehlendes_Fika_blockiert_andere_Mods_warnen_nur()
    {
        var mods = new List<InstalledMod> { Mod(2326, "Fika"), Mod(791, "SAIN"), Mod(null, "Eigene") };
        var plan = UpdatePlanner.Build(("5.0.0", "1.48982"), Release("5.0.1", "48982"), null, false, mods, [2326], []);
        Assert.True(plan.CanRun); Assert.Equal(2, plan.MissingMods.Count);
        Assert.False(UpdatePlanner.Build(("5.0.0", "1.48982"), Release("5.0.1", "48982"), null, false, mods, [791], []).CanRun);
    }

    [Fact]
    public void Readiness_zaehlt_Ersatz_mit_und_Ueberholtes_nicht()
    {
        List<CatalogMod> catalog = [new("Fika", 1, null, true, false, null, []), new("Realism", 2, null, false, false, null, [new(3, "Rework", null)]), new("Weg", 4, null, false, false, null, []), new("Alt", 5, null, false, false, "unnötig", [])];
        var ready = ReadinessService.Evaluate("5.0.0", catalog, [], [1, 3]);
        Assert.Equal((3, 1, 1, true), (ready.Total, ready.Ready, ready.Alternative, ready.Playable));
        Assert.False(ReadinessService.Evaluate("5.0.0", catalog, [], [3]).Playable);
        Assert.True(ReadinessService.Catalog().Count > 40);
    }
}

public class LogTests
{
    [Fact]
    public void Erkennt_Start_und_haeufige_Probleme()
    {
        Assert.True(LogAnalyzer.IsStarted("Der Server ist gestartet, viel Spaß beim Spielen"));
        Assert.Equal("Alles gut", LogAnalyzer.Parse("\u001b[32mAlles gut\u001b[0m").Text);
        Assert.Contains("Port", LogAnalyzer.Analyze([LogAnalyzer.Parse("Failed to bind to address https://0.0.0.0:6969: address already in use.")]).Single().Title);
        Assert.Contains("passt nicht", LogAnalyzer.Analyze([LogAnalyzer.Parse("Mod `X` was built for a different version of SPT and was not loaded. Reason: alt")]).Single().Title);
        Assert.Contains("fehlt eine andere", LogAnalyzer.Analyze([LogAnalyzer.Parse("Mod Questing Bots erfordert die Installation von BigBrain.")]).Single().Title);
        Assert.Empty(LogAnalyzer.Analyze([LogAnalyzer.Parse("Mod: Fika - Server Version: 3.0.0 von: Fika geladen (targets SPT: ~5.0.0)")]));
        Assert.Empty(LogAnalyzer.Analyze([LogAnalyzer.Parse("Server: Startprozesse werden ausgeführt...")]));
    }
}
