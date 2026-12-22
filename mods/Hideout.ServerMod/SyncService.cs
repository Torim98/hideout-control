using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Hideout.Shared;
using SPTarkov.DI.Annotations;

namespace Hideout.ServerMod;

[Injectable(InjectionType.Singleton)]
public sealed class SyncService(Storage storage)
{
    private readonly ConcurrentDictionary<string, (long Size, DateTime Modified, string Hash)> _hashes = new();

    public SyncManifest Build()
    {
        var files = new DirectoryInfo(storage.SyncRoot).EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(file =>
            {
                var path = Path.GetRelativePath(storage.SyncRoot, file.FullName).Replace('\\', '/');
                return new SyncFile(path, file.Length, HashOf(file));
            })
            .OrderBy(file => file.Path, StringComparer.Ordinal).ToList();
        var revision = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', files.Select(file => $"{file.Path}|{file.Sha256}"))));
        return new SyncManifest(Convert.ToHexString(revision)[..16], files);
    }

    /// <summary>Liefert nur Dateien, die wirklich im Sync-Ordner liegen. „..“ und absolute Pfade laufen ins Leere.</summary>
    public string? Resolve(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        var root = Path.GetFullPath(storage.SyncRoot) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root, StringComparison.Ordinal) && File.Exists(full) ? full : null;
    }

    private string HashOf(FileInfo file)
    {
        if (_hashes.TryGetValue(file.FullName, out var known) && known.Size == file.Length && known.Modified == file.LastWriteTimeUtc) return known.Hash;
        using var stream = file.OpenRead();
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        _hashes[file.FullName] = (file.Length, file.LastWriteTimeUtc, hash);
        return hash;
    }
}
