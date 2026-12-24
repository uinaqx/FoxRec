using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

internal sealed record ProjectVersion(string File, DateTimeOffset SavedAt, long Size);

public sealed partial class Project
{
    static string VersionsPath(string manifest) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!,
        ".foxrec-versions", Path.GetFileName(manifest));

    static bool VersionsSafe(string directory)
    {
        // A downloaded project must not redirect version management outside
        // its own folder. Only our exact generated names can be rotated.
        foreach (string dir in new[] { Path.GetDirectoryName(directory)!, directory })
        {
            try { if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }

    internal static List<ProjectVersion> Versions(string manifest)
    {
        var result = new List<ProjectVersion>();
        var path = VersionsPath(manifest);
        if (!Directory.Exists(path) || !VersionsSafe(path)) return result;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*.rev").Take(4096))
        {
            string name = Path.GetFileNameWithoutExtension(file.Name);
            int separator = name.IndexOf('-');
            if (separator != 19 || !long.TryParse(name[..separator], out var ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks ||
                !Guid.TryParseExact(name[(separator + 1)..], "N", out _) || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            result.Add(new(file.FullName, new DateTimeOffset(ticks, TimeSpan.Zero), file.Length));
        }
        return result.OrderByDescending(r => r.SavedAt).ToList();
    }

    // Keep three immediate predecessors, then space older recovery points
    // across the editing session. Media stays in its original location.
    static void TrimVersions(string manifest)
    {
        var versions = Versions(manifest);
        long bytes = 0;
        var buckets = new HashSet<long>();
        int kept = 0;
        foreach (var v in versions)
        {
            long slot = v.SavedAt.Ticks / TimeSpan.TicksPerMinute / 5;
            if (kept < 3 || kept < 12 && bytes + v.Size <= 128L * 1024 * 1024 && buckets.Add(slot))
            {
                kept++; bytes += v.Size;
            }
            else File.Delete(v.File);
        }
    }

    static bool EqualContents(string current, string staged)
    {
        using var a = File.OpenRead(current);
        using var b = File.OpenRead(staged);
        if (a.Length != b.Length) return false;
        byte[] data = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            while (true)
            {
                int n = a.ReadAtLeast(data.AsSpan(0, 16384), 16384, throwOnEndOfStream: false);
                if (n == 0) return true;
                b.ReadExactly(data, 16384, n);
                if (!data.AsSpan(0, n).SequenceEqual(data.AsSpan(16384, n))) return false;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(data); }
    }

    // A reader (search indexer, file watcher or cloud sync client) can
    // temporarily omit FILE_SHARE_DELETE. Retry the atomic rename only.
    // Never truncate the destination or journal a fresh copy for a retry.
    static void PublishFile(string staged, string target, bool replace, CancellationToken token)
    {
        for (int attempt = 0; ; ++attempt)
        {
            token.ThrowIfCancellationRequested();
            try { File.Move(staged, target, replace); return; }
            catch (Exception e) when (replace && attempt < (token.CanBeCanceled ? 10 : 6) &&
                (e is IOException or UnauthorizedAccessException) &&
                ((e.HResult & 0xffff) is 5 or 32 or 33) && File.Exists(target))
            {
                int delay = Math.Min(120, 6 << attempt);
                if (token.CanBeCanceled) token.WaitHandle.WaitOne(delay);
                else Thread.Sleep(delay);
            }
        }
    }

    // Stage beside the destination and flush before switching names.
    // Unsupported filesystems can still save atomically without a journal.
    internal bool SaveDocument(CancellationToken token, bool keepVersion, bool createOnly = false)
    {
        token.ThrowIfCancellationRequested();
        string file = ProjectFile;
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this, Json);
                token.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (!createOnly && keepVersion && File.Exists(file))
            {
                string? committedBackup = null;
                try
                {
                    var folder = VersionsPath(file);
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 && VersionsSafe(folder))
                    {
                        if (EqualContents(file, temp)) return true;
                        Directory.CreateDirectory(folder);
                        string backup = Path.Combine(folder, $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}.rev");
                        token.ThrowIfCancellationRequested();
                        File.Copy(file, backup, false);
                        committedBackup = backup;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                try { PublishFile(temp, file, true, token); }
                catch
                {
                    if (committedBackup != null)
                        try { File.Delete(committedBackup); }
                        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                    throw;
                }
                if (committedBackup != null)
                    try { TrimVersions(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return committedBackup != null;
            }
            PublishFile(temp, file, !createOnly, token);
            return true;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static Project ReadVersion(string manifest, ProjectVersion version)
    {
        string file = Path.GetFullPath(manifest);
        var versions = Versions(file);
        if (!versions.Contains(version)) throw new InvalidDataException("Project version is unavailable");
        var restored = ReadDocument(version.File, file);
        return restored;
    }

    // Open a damaged manifest's recovery point under a fresh filename.
    // Keep both the unreadable original and its existing history untouched.
    internal static Project RecoverVersion(string manifest, ProjectVersion version)
    {
        var recovered = ReadVersion(manifest, version);
        recovered.ProjectFileName = $"recovered-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.foxrec";
        recovered.Save();
        return recovered;
    }
}
