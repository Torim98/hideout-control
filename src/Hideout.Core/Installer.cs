using System.IO.Compression;
using SharpCompress.Readers;
using SharpHPatchZ;

namespace Hideout.Core;

public static class Archives
{
    /// <summary>Entpackt zip, 7z, rar und tar. <paramref name="map"/> liefert den Zielpfad oder null zum Überspringen.</summary>
    /// <param name="staging">Zwischenordner auf demselben Laufwerk wie das Ziel, wird danach gelöscht.</param>
    public static async Task Extract(string archive, string staging, Func<string, string?> map, IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (IsSevenZip(archive)) { await WithSevenZip(archive, staging, map, progress, token); return; }
        using var source = SharpCompress.Archives.ArchiveFactory.Open(archive, new ReaderOptions());
        if (source.IsSolid)
        {
            using var reader = source.ExtractAllEntries();
            while (reader.MoveToNextEntry())
                if (!reader.Entry.IsDirectory && Open(reader.Entry.Key) is { } file) await using (file) reader.WriteEntryTo(file);
            return;
        }
        var entries = source.Entries.Where(entry => !entry.IsDirectory).ToList();
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (Open(entries[index].Key) is { } file)
                await using (file) await using (var input = entries[index].OpenEntryStream()) await input.CopyToAsync(file, token);
            progress?.Report((index + 1) * 100.0 / entries.Count);
        }

        FileStream? Open(string? key)
        {
            if (key is null || map(key.Replace('\\', '/')) is not { } target) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            return new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 18);
        }
    }

    /// <summary>Lässt sich das Inhaltsverzeichnis lesen? Fehlerseiten und abgeschnittene Downloads fallen hier durch.</summary>
    public static bool IsReadable(string archive)
    {
        try { using var source = SharpCompress.Archives.ArchiveFactory.Open(archive, new ReaderOptions()); return source.Entries.Any(entry => !entry.IsDirectory); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or UnauthorizedAccessException)) { return false; }
    }

    public static List<string> List(string archive)
    {
        using var source = SharpCompress.Archives.ArchiveFactory.Open(archive, new ReaderOptions());
        return source.Entries.Where(entry => !entry.IsDirectory && entry.Key is not null).Select(entry => entry.Key!.Replace('\\', '/')).ToList();
    }

    private static bool IsSevenZip(string archive)
    {
        using var file = File.OpenRead(archive);
        Span<byte> head = stackalloc byte[6];
        return file.ReadAtLeast(head, 6, false) == 6 && head.SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]);
    }

    // Verwaltete 7z-Entpacker brauchen für das SPT-Paket über eine halbe Stunde, 7-Zip wenige Sekunden
    private static async Task WithSevenZip(string archive, string staging, Func<string, string?> map, IProgress<double>? progress, CancellationToken token)
    {
        var program = await SevenZip.Locate(token);
        Directory.CreateDirectory(staging);
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "x", "-y", "-bso0", "-bsp1", "-o" + staging, archive }) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!;
            await using var cancel = token.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var buffer = new char[256];
            for (int read; (read = await process.StandardOutput.ReadAsync(buffer)) > 0;)
                if (System.Text.RegularExpressions.Regex.Matches(new string(buffer, 0, read), @"(\d+)%") is { Count: > 0 } hits) progress?.Report(double.Parse(hits[^1].Groups[1].Value) * 0.95);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException($"7-Zip meldet Fehler {process.ExitCode}: {(await errors).Trim()}");

            foreach (var file in Directory.EnumerateFiles(staging, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (map(Path.GetRelativePath(staging, file).Replace('\\', '/')) is not { } target) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, true);
            }
            progress?.Report(100);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}

/// <summary>Holt bei Bedarf das offizielle 7-Zip, festgelegt auf eine Version samt Prüfsumme.</summary>
internal static class SevenZip
{
    private const string Release = "https://github.com/ip7z/7zip/releases/download/26.06/";
    private const string LinuxProgramHash = "F94066E93F9A807547A3BFF1021B3EC79D5EA4F57DFEAD018E9698182AD283B5";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string> Locate(CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            var windows = OperatingSystem.IsWindows();
            var (file, hash) = windows ? ("7zr.exe", "e80db2dad715a6c5adabe292d31ed54e11f4e9b99ca349827b50573b175891bc") : ("7z2606-linux-x64.tar.xz", "2b539cf067b2ad48e1baa5093dbaa8818b73542d1222a0ffde9dc5f2922ea62e");
            var download = Path.Combine(AppPaths.Cache, "7zip-26.06-" + file);
            await Net.Download([Release + file], download, path => Hashes.IsSha256(path, hash), null, "7-Zip laden", token);
            if (windows) return download;

            var program = Path.Combine(AppPaths.Cache, "7zip-26.06-7zz");
            if (File.Exists(program) && Hashes.IsSha256(program, LinuxProgramHash)) return program;
            // SharpCompress 1.0.0 liest diese xz-Datei fehlerhaft, das Programm stürzt danach ab. tar gehört zu jedem Linux.
            var folder = Directory.CreateTempSubdirectory("hideout-7zip-").FullName;
            try
            {
                using var tar = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tar") { ArgumentList = { "-xJf", download, "-C", folder, "7zz" }, UseShellExecute = false })!;
                await tar.WaitForExitAsync(token);
                var unpacked = Path.Combine(folder, "7zz");
                if (tar.ExitCode != 0 || !Hashes.IsSha256(unpacked, LinuxProgramHash)) throw new HideoutException("7-Zip konnte nicht eingerichtet werden. Sind tar und xz installiert?");
                File.SetUnixFileMode(unpacked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.Move(unpacked, program, true);
                return program;
            }
            finally { Directory.Delete(folder, true); }
        }
        finally { Gate.Release(); }
    }
}

public sealed record InstallRequest(string Target, SptRelease Release, GameInstall? Game);

/// <summary>Installiert SPT wie der offizielle Installer: Spiel kopieren, Kopie zurückpatchen, SPT-Paket darüber entpacken.</summary>
public static class SptInstaller
{
    private const string Marker = ".hideout-unvollstaendig";

    /// <summary>Vorschlag für den Zielordner: angefangene Installation fortsetzen, sonst das Laufwerk mit dem meisten Platz.</summary>
    public static string SuggestTarget()
    {
        if (!OperatingSystem.IsWindows()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games", "SPT-5");
        var drives = DriveInfo.GetDrives().Where(drive => drive is { DriveType: DriveType.Fixed, IsReady: true }).Select(drive => (drive.Name, drive.AvailableFreeSpace)).ToList();
        return SuggestTarget(drives, folder => File.Exists(Path.Combine(folder, Marker)), folder => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any());
    }

    internal static string SuggestTarget(IReadOnlyList<(string Root, long Free)> drives, Func<string, bool> unfinished, Func<string, bool> occupied)
    {
        var folders = drives.OrderByDescending(drive => drive.Free).Select(drive => Path.Combine(drive.Root, "Games", "SPT-5")).DefaultIfEmpty(@"C:\Games\SPT-5").ToList();
        if (folders.Find(folder => unfinished(folder)) is { } resume) return resume;
        var target = folders[0];
        for (var number = 2; occupied(target); number++) target = $"{folders[0]}-{number}";
        return target;
    }

    /// <param name="withGame">Platz fürs Spiel einrechnen, auch wenn das EFT erst noch installiert wird.</param>
    public static void CheckTarget(InstallRequest request, bool withGame = false)
    {
        var target = Path.GetFullPath(request.Target);
        if (request.Game is { } game && (Overlaps(target, game.Path) || Overlaps(game.Path, target)))
            throw new HideoutException("SPT darf nicht in den Ordner deines Original-EFT");
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() && !File.Exists(Path.Combine(target, Marker)))
            throw new HideoutException("Der Zielordner ist nicht leer. Bitte einen neuen Ordner wählen.");
        var parts = target.Split(Path.DirectorySeparatorChar);
        if (parts.Any(part => part is "Program Files" or "Program Files (x86)" or "Windows" or "Desktop" or "Downloads") || target.IndexOfAny([';', ',', '[', ']', '{', '}']) >= 0)
            throw new HideoutException("Bitte keinen geschützten Ordner und keine Sonderzeichen verwenden, z. B. D:\\Games\\SPT-5");
        var need = (request.Game is null && !withGame ? 3L : 85L) << 30;
        var free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(target)! : ExistingParent(target)).AvailableFreeSpace;
        if (!File.Exists(Path.Combine(target, Marker)) && free < need)
            throw new HideoutException($"Zu wenig Platz: {Text.Size(need)} nötig, {Text.Size(free)} frei");
    }

    public static async Task Install(InstallRequest request, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        CheckTarget(request);
        var route = request.Game is null ? [] : ReleaseService.Route(await ReleaseService.Patches(token), request.Game.Build, request.Release.Build);

        // Erst alles laden, dann kopieren: Fehlt ein Download, war das lange Kopieren sonst umsonst
        var package = await DownloadPackage(request.Release, progress, token);
        var patches = new List<(PatchDocument Document, Func<string, string> Blob)>();
        foreach (var patch in route) patches.Add(await DownloadPatch(patch, progress, token));

        var target = Directory.CreateDirectory(request.Target).FullName;
        var marker = Path.Combine(target, Marker);
        await File.WriteAllTextAsync(marker, request.Release.FullVersion, token);

        if (request.Game is { } game)
        {
            await CopyGame(game.Path, target, progress, token);
            foreach (var (document, blob) in patches) await Task.Run(() => ApplyPatch(target, document, blob, progress, token), token);
        }
        await Unpack(package, target, progress, token);
        SptBuild.Finish(new SptInstall(target), request.Release);
        File.Delete(marker);
        progress.Report(new StepProgress("Fertig", 100));
    }

    /// <summary>Aktualisierung innerhalb derselben EFT-Version, etwa 5.0.0 auf 5.0.1. Profile, Mods und Einstellungen bleiben.</summary>
    public static async Task UpdateInPlace(SptInstall install, SptRelease release, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var current = install.Version() ?? throw new HideoutException("Die vorhandene Installation ist unvollständig");
        if (!current.Eft.EndsWith("." + release.ClientVersion) || !SameLine(current.Spt, release.FullVersion))
            throw new HideoutException($"Von {current.Spt} auf {release.FullVersion} ist eine neue Installation nötig");
        var package = await DownloadPackage(release, progress, token);
        SptBuild.Begin(install);
        await Unpack(package, install.Root, progress, token, keepUser: true);
        SptBuild.Finish(install, release);
    }

    public static bool SameLine(string a, string b) => string.Join('.', a.Split('.').Take(2)) == string.Join('.', b.Split('.').Take(2));

    private static Task<string> DownloadPackage(SptRelease release, IProgress<StepProgress> progress, CancellationToken token) => DownloadPackage(release, AppPaths.Cache, progress, token);
    internal static async Task<string> DownloadPackage(SptRelease release, string folder, IProgress<StepProgress> progress, CancellationToken token)
    {
        var links = release.Mirrors.Where(mirror => mirror.DownloadUrl is not null).ToList();
        var hash = links.FirstOrDefault()?.Hash ?? throw new HideoutException("Zu dieser SPT-Version gibt es keinen geprüften Download");
        var file = Path.Combine(folder, Path.GetFileName(new Uri(links[0].DownloadUrl!).LocalPath));
        await Net.Download(links.Select(link => link.DownloadUrl!).ToList(), file, path => Hashes.IsMd5(path, hash), progress, $"SPT {release.FullVersion} laden", token);
        return file;
    }

    private static async Task Unpack(string package, string target, IProgress<StepProgress> progress, CancellationToken token, bool keepUser = false)
    {
        var percent = new Progress<double>(value => progress.Report(new StepProgress("SPT entpacken", value)));
        await Task.Run(() => Archives.Extract(package, Path.Combine(target, ".hideout-entpacken"), entry =>
        {
            var path = SafePath.Combine(target, entry);
            return keepUser && File.Exists(path) && (entry.StartsWith("SPT_Runtime/user/") || entry.StartsWith("BepInEx/config/")) ? null : path;
        }, percent, token), token);
        if (OperatingSystem.IsWindows()) return;
        foreach (var program in Directory.GetFiles(Path.Combine(target, "SPT_Runtime"), "*.Linux"))
            File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static async Task CopyGame(string source, string target, IProgress<StepProgress> progress, CancellationToken token)
    {
        var files = new DirectoryInfo(source).EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(file => (file, relative: Path.GetRelativePath(source, file.FullName).Replace('\\', '/')))
            .Where(entry => !entry.relative.StartsWith("Logs/", StringComparison.OrdinalIgnoreCase) && !entry.relative.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                && !entry.relative.StartsWith("Hideout-Workbench", StringComparison.OrdinalIgnoreCase)).ToList();
        var total = files.Sum(entry => entry.file.Length);
        long done = 0;
        foreach (var (file, relative) in files)
        {
            token.ThrowIfCancellationRequested();
            var destination = new FileInfo(SafePath.Combine(target, relative));
            // Nach einem Abbruch weitermachen. Gepatchte Dateien tragen ein neues Datum und werden neu kopiert.
            if (!destination.Exists || destination.Length != file.Length || destination.LastWriteTimeUtc != file.LastWriteTimeUtc)
            {
                destination.Directory!.Create();
                await using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                await using (var output = new FileStream(destination.FullName, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) await input.CopyToAsync(output, 1 << 20, token);
                File.SetLastWriteTimeUtc(destination.FullName, file.LastWriteTimeUtc);
            }
            done += file.Length;
            progress.Report(new StepProgress("Spiel kopieren", done * 100.0 / Math.Max(1, total), $"{Text.Size(done)} von {Text.Size(total)}"));
        }
    }

    private static Task<(PatchDocument, Func<string, string>)> DownloadPatch(SptPatch patch, IProgress<StepProgress> progress, CancellationToken token) => DownloadPatch(patch, Directory.CreateDirectory(Path.Combine(AppPaths.Cache, "patches")).FullName, progress, token);
    internal static async Task<(PatchDocument, Func<string, string>)> DownloadPatch(SptPatch patch, string folder, IProgress<StepProgress> progress, CancellationToken token)
    {
        var label = $"Patch {patch.SourceClientVersion} → {patch.TargetClientVersion} laden";
        var links = patch.Mirrors.Select(mirror => mirror.Document).OfType<string>().ToList();
        var file = Path.Combine(folder, $"{patch.SourceClientVersion}-{patch.TargetClientVersion}.json");
        await Net.Download(links, file, path => Hashes.IsSha256(path, patch.Document), progress, label, token);
        var document = CoreJson.Load<PatchDocument>(file)!;
        string Blob(string hash) => Path.Combine(folder, hash);
        foreach (var hash in document.Entries.Select(entry => entry.Blob).OfType<string>().Distinct())
        {
            if (!hash.All(char.IsAsciiHexDigit)) throw new HideoutException("Das Patch-Dokument ist beschädigt");
            await Net.Download(links.Select(link => link[..(link.LastIndexOf('/') + 1)] + "blobs/" + hash).ToList(), Blob(hash), path => Hashes.IsSha256(path, hash), progress, label, token);
        }
        return (document, Blob);
    }

    internal static void ApplyPatch(string target, PatchDocument document, Func<string, string> blob, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var temp = Directory.CreateTempSubdirectory("hideout-patch-").FullName;
        try
        {
            var work = new List<(string Path, string Kind, string? Source)>();
            foreach (var entry in document.Entries)
            {
                if (entry.Kind != "bundle") { work.Add((entry.Path!, entry.Kind, entry.Blob is null ? null : blob(entry.Blob))); continue; }
                using var zip = ZipFile.OpenRead(blob(entry.Blob!));
                foreach (var file in zip.Entries.Where(file => file.Name.Length > 0))
                {
                    var name = file.FullName.Replace('\\', '/');
                    var kind = Path.GetExtension(name).TrimStart('.');
                    var source = SafePath.Combine(temp, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                    file.ExtractToFile(source, true);
                    // Im Bündel liegen neue Dateien unkomprimiert, einzeln als gzip
                    work.Add((name[..^(kind.Length + 1)], kind == "new" ? "plain" : kind, source));
                }
            }
            for (var index = 0; index < work.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var (relative, kind, source) = work[index];
                var path = SafePath.Combine(target, relative);
                switch (kind)
                {
                    case "del": File.Delete(path); break;
                    case "plain": Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.Copy(source!, path, true); break;
                    case "new":
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        using (var input = new GZipStream(File.OpenRead(source!), CompressionMode.Decompress))
                        using (var output = File.Create(path)) input.CopyTo(output);
                        break;
                    case "delta": ApplyDelta(path, source!); break;
                    default: throw new HideoutException($"Unbekannte Patch-Art „{kind}“. Bitte Hideout Control aktualisieren.");
                }
                progress?.Report(new StepProgress("Spiel zurückpatchen", (index + 1) * 100.0 / work.Count, relative));
            }
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void ApplyDelta(string path, string delta)
    {
        if (!File.Exists(path)) throw new HideoutException($"Im Spiel fehlt {Path.GetFileName(path)}. Bitte EFT im Launcher überprüfen lassen.");
        var output = path + ".decoded";
        try
        {
            var info = HPatch.CreateInstance(delta, default);
            var result = HPatch.Patch(info, delta, path, output);
            if (!result.IsSuccessful) throw new HideoutException($"{Path.GetFileName(path)} passt nicht zum Patch. Bitte EFT im Launcher überprüfen lassen.", result.Exception);
            File.Move(output, path, true);
        }
        finally { File.Delete(output); }
    }

    private static bool Overlaps(string child, string parent) =>
        (Path.GetFullPath(child) + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string ExistingParent(string path)
    {
        while (!Directory.Exists(path)) path = Path.GetDirectoryName(path)!;
        return path;
    }
}
