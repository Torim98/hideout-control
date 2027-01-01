using System.Diagnostics;
using System.IO.Compression;
using System.IO.Hashing;

namespace Hideout.Core;

public sealed record FullBackupResult(string FirstPart, int Parts, int Files, long SourceSize, long Size);

/// <summary>Sichert den ganzen Spielordner samt Hideout Control als ZIP in Teilen. Gedacht für den Fall, dass SPT und die Mods nicht mehr zu laden sind.</summary>
public static class FullBackup
{
    /// <summary>Knapp unter 4 GiB, damit die Teile auch auf FAT32 passen.</summary>
    public const long PartSize = 4092L << 20;
    private static readonly string[] Programs = ["EscapeFromTarkov", "SPT.Server", "SPT.Server.Linux", "SPT.Launcher", "SPT.Launcher.Linux"];

    public static void EnsureIdle()
    {
        foreach (var name in Programs)
        {
            var running = Process.GetProcessesByName(name);
            foreach (var process in running) process.Dispose();
            if (running.Length > 0) throw new HideoutException($"Bitte erst {name} beenden, sonst passen die gesicherten Dateien nicht zusammen");
        }
    }

    public static Task<FullBackupResult> Create(SptInstall install, string folder, string? program, IProgress<StepProgress>? progress = null, CancellationToken token = default, long partSize = PartSize) =>
        Task.Run(() => Run(install, Path.GetFullPath(folder), program, progress, partSize, token), token);

    private static FullBackupResult Run(SptInstall install, string folder, string? program, IProgress<StepProgress>? progress, long partSize, CancellationToken token)
    {
        var root = Path.GetFullPath(install.Root).TrimEnd(Path.DirectorySeparatorChar);
        if ((folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new HideoutException("Die Vollsicherung darf nicht im Spielordner selbst liegen");
        Directory.CreateDirectory(folder);

        var files = new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(file => file.FullName != program)
            .Select(file => (Source: file.FullName, Entry: Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), file.Length)).ToList();
        if (files.Count == 0) throw new HideoutException($"In {root} liegt nichts zum Sichern");
        if (program is not null)
        {
            var name = Path.GetFileName(program);
            files.RemoveAll(file => file.Entry.Equals(name, StringComparison.OrdinalIgnoreCase));
            files.Add((program, name, new FileInfo(program).Length));
        }
        var total = files.Sum(file => file.Length);
        var free = new DriveInfo(folder).AvailableFreeSpace;
        if (free < total) throw new HideoutException($"In {folder} sind nur {Text.Size(free)} frei, sicher reichen {Text.Size(total)}");

        var target = Path.Combine(folder, $"SPT-{install.Version()?.Spt ?? "unbekannt"}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        var output = new SplitWriter(target, partSize);
        try
        {
            using (output)
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var report = new Meter(progress, "Vollsicherung schreiben", total);
                foreach (var file in files)
                {
                    // Spieldaten sind schon gepackt: „Optimal“ spart nur 2 % und dauert doppelt so lang
                    var entry = zip.CreateEntry(file.Entry, CompressionLevel.Fastest);
                    entry.LastWriteTime = File.GetLastWriteTime(file.Source);
                    if (!OperatingSystem.IsWindows()) entry.ExternalAttributes = (int)File.GetUnixFileMode(file.Source) << 16;
                    using var source = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
                    using var into = entry.Open();
                    Pump(source, report, token, into.Write);
                }
            }
            Verify(output.Parts, files.Count, progress, token);
            // Erst geprüfte Teile bekommen ihren richtigen Namen. „.part“ lädt Nextcloud nicht hoch
            var parts = output.Parts.Select(part => part[..^SplitWriter.Unfinished.Length]).ToList();
            for (var i = 0; i < parts.Count; i++) File.Move(output.Parts[i], parts[i]);
            return new FullBackupResult(parts[0], parts.Count, files.Count, total, parts.Sum(part => new FileInfo(part).Length));
        }
        catch
        {
            foreach (var part in output.Parts) File.Delete(part);
            throw;
        }
    }

    /// <summary>Liest alles noch einmal zurück und vergleicht die Prüfsummen.</summary>
    internal static void Verify(IReadOnlyList<string> parts, int expected, IProgress<StepProgress>? progress, CancellationToken token)
    {
        try
        {
            using var zip = new ZipArchive(new SplitReader(parts), ZipArchiveMode.Read);
            if (zip.Entries.Count != expected) throw new InvalidDataException("Dateien fehlen");
            var report = new Meter(progress, "Vollsicherung prüfen", zip.Entries.Sum(entry => entry.Length));
            foreach (var entry in zip.Entries)
            {
                var crc = new Crc32();
                long length = 0;
                using var source = entry.Open();
                Pump(source, report, token, block => { crc.Append(block); length += block.Length; });
                if (length != entry.Length || crc.GetCurrentHashAsUInt32() != entry.Crc32) throw new InvalidDataException(entry.FullName);
            }
        }
        catch (InvalidDataException ex) { throw new HideoutException($"Die Vollsicherung ist beschädigt: {ex.Message}", ex); }
    }

    private static void Pump(Stream source, Meter report, CancellationToken token, Action<ReadOnlySpan<byte>> sink)
    {
        var buffer = new byte[1 << 20];
        for (int read; (read = source.Read(buffer)) > 0;)
        {
            token.ThrowIfCancellationRequested();
            sink(buffer.AsSpan(0, read));
            report.Add(read);
        }
    }

    private sealed class Meter(IProgress<StepProgress>? progress, string label, long total)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private TimeSpan _last;
        private long _done;

        public void Add(int bytes)
        {
            _done += bytes;
            if (_clock.Elapsed - _last < TimeSpan.FromMilliseconds(200)) return;
            _last = _clock.Elapsed;
            progress?.Report(new StepProgress(label, total > 0 ? Math.Min(100, _done * 100.0 / total) : null, $"{Text.Size(_done)} von {Text.Size(total)} · {Text.Size((long)(_done / _last.TotalSeconds))}/s"));
        }
    }
}

/// <summary>Schreibt einen Strom fortlaufend in Dateien fester Größe: name.zip.001, name.zip.002 und so weiter.</summary>
internal sealed class SplitWriter(string target, long partSize) : Stream
{
    public const string Unfinished = ".part";
    private FileStream? _current;
    public List<string> Parts { get; } = [];

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            if (_current is null || _current.Position >= partSize)
            {
                _current?.Dispose();
                var path = $"{target}.{Parts.Count + 1:000}{Unfinished}";
                _current = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
                Parts.Add(path);
            }
            var count = (int)Math.Min(buffer.Length, partSize - _current.Position);
            _current.Write(buffer[..count]);
            buffer = buffer[count..];
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Flush() => _current?.Flush();
    protected override void Dispose(bool disposing) { if (disposing) _current?.Dispose(); base.Dispose(disposing); }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>Liest die Teile wieder wie eine einzige Datei.</summary>
internal sealed class SplitReader : Stream
{
    private readonly List<(FileStream File, long Start)> _parts = [];

    public SplitReader(IEnumerable<string> parts)
    {
        foreach (var part in parts)
        {
            var file = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            _parts.Add((file, Length));
            Length += file.Length;
        }
    }

    public override int Read(Span<byte> buffer)
    {
        if (Position >= Length || buffer.Length == 0) return 0;
        var (file, start) = _parts.FindLast(part => part.Start <= Position);
        if (file.Position != Position - start) file.Position = Position - start;
        var read = file.Read(buffer);
        Position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
    protected override void Dispose(bool disposing) { if (disposing) foreach (var part in _parts) part.File.Dispose(); base.Dispose(disposing); }
    public override long Length { get; }
    public override long Position { get; set; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
