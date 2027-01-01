using System.IO.Compression;
using Hideout.Core;
using Xunit;

namespace Hideout.Tests;

public class FullBackupTests
{
    private static string[] Parts(string folder) => Directory.GetFiles(folder).Order().ToArray();

    [Fact]
    public async Task Vollsicherung_in_Teilen_ergibt_zusammengesetzt_ein_normales_Zip()
    {
        using var temp = new TempFolder();
        var root = Path.Combine(temp.Path, "spt"); var target = Path.Combine(temp.Path, "ziel");
        var noise = new byte[50_000]; new Random(1).NextBytes(noise);
        Directory.CreateDirectory(Path.Combine(root, "BepInEx"));
        File.WriteAllBytes(Path.Combine(root, "BepInEx", "daten.bin"), noise);
        File.WriteAllText(Path.Combine(root, "leer.txt"), "");
        var program = Path.Combine(temp.Path, "HideoutControl.exe"); File.WriteAllText(program, "programm");

        var result = await FullBackup.Create(new SptInstall(root), target, program, partSize: 20_000);
        var parts = Parts(target);
        Assert.Equal((3, 3), (result.Parts, result.Files));
        Assert.EndsWith(".zip.001", parts[0]); Assert.EndsWith(".zip.003", parts[2]);
        Assert.All(parts[..2], part => Assert.Equal(20_000, new FileInfo(part).Length));

        using var zip = new ZipArchive(new MemoryStream(parts.SelectMany(File.ReadAllBytes).ToArray()));
        Assert.Equal(["BepInEx/daten.bin", "HideoutControl.exe", "leer.txt"], zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        using var content = new MemoryStream(); using (var stream = zip.GetEntry("BepInEx/daten.bin")!.Open()) stream.CopyTo(content);
        Assert.Equal(noise, content.ToArray());

        var broken = File.ReadAllBytes(parts[1]); broken[9_000] ^= 0xFF; File.WriteAllBytes(parts[1], broken);
        Assert.Throws<HideoutException>(() => FullBackup.Verify(parts, 3, null, default));
    }

    [Fact]
    public async Task Abbruch_hinterlaesst_nichts_und_Ziel_im_Spielordner_ist_verboten()
    {
        using var temp = new TempFolder();
        var root = Path.Combine(temp.Path, "spt"); var target = Path.Combine(temp.Path, "ziel");
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "a.txt"), "a");
        await Assert.ThrowsAsync<HideoutException>(() => FullBackup.Create(new SptInstall(root), Path.Combine(root, "backup"), null));
        // Eine gesperrte Datei lässt die Sicherung scheitern
        using (new FileStream(Path.Combine(root, "b.txt"), FileMode.Create, FileAccess.Write, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => FullBackup.Create(new SptInstall(root), target, null));
        Assert.Empty(Parts(target));
    }
}
