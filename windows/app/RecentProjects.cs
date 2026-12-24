using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

internal sealed record RecentProject(string File, string Title, DateTime Seen, bool Pinned, bool Recoverable,
    int Width, int Height, double SourceLength)
{
    internal string Folder => Path.GetDirectoryName(File)!;
    internal bool Matches(string query) => Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        File.Contains(query, StringComparison.OrdinalIgnoreCase);
}

// Only paths, times and pins go in local settings. Read at most the header
// of each project when browsing. Listing never starts media import or recovery.
internal sealed class RecentProjects
{
    internal static readonly RecentProjects Local = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "recent.json"));
    sealed record Visit(string File, DateTime Opened, bool Pinned);
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    static readonly object gate = new();
    readonly string history;
    internal RecentProjects(string path) => history = path;

    List<Visit> Read()
    {
        try
        {
            var info = new FileInfo(history);
            if (!info.Exists || info.Length > 1024 * 1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
            var visits = JsonSerializer.Deserialize<List<Visit>>(File.ReadAllBytes(history));
            return visits?.Where(v => v != null && !string.IsNullOrWhiteSpace(v.File) &&
                Path.IsPathFullyQualified(v.File) && Imports.IsProject(v.File)).DistinctBy(v => v.File, Paths).Take(80).ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    internal bool Remember(string file, bool? pinned = null)
    {
        lock (gate)
        {
            try
            {
                var full = Path.GetFullPath(file);
                if (!Imports.IsProject(full)) return false;
                var existing = Read();
                var prior = existing.FirstOrDefault(v => Paths.Equals(v.File, full));
                existing.RemoveAll(v => Paths.Equals(v.File, full));
                if (pinned == true && existing.Count(v => v.Pinned) >= 32) return false;
                var row = new Visit(full, DateTime.UtcNow, pinned ?? prior?.Pinned ?? false);
                existing.Insert(0, row);
                // Keep room for recently opened items even with many pins.
                var keep = existing.Where(v => v.Pinned).Take(32).Concat(existing.Where(v => !v.Pinned).Take(48));
                Directory.CreateDirectory(Path.GetDirectoryName(history)!);
                Project.SaveJson(history, JsonSerializer.Serialize(keep));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }
    internal void Clear() { lock (gate) File.Delete(history); }

    static bool Regular(FileSystemInfo info) => info.Exists &&
        (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
    static RecentProject? Inspect(string manifest, Visit? saved)
    {
        var file = new FileInfo(manifest);
        if (file.Directory is not { } parent || !Regular(parent)) return null;
        string title = parent.Name;
        int width = 0, height = 0;
        double duration = 0;
        bool recoverable = !file.Exists;
        if (recoverable)
        {
            // Do not turn a stale entry or custom filename into a new project.
            if (file.Name != "project.foxrec" || File.Exists(Path.Combine(parent.FullName, "project.dogscwin"))) return null;
            file = new FileInfo(Path.Combine(parent.FullName, "screen.mp4"));
        }
        if (!Regular(file)) return null;
        if (!recoverable)
        {
            if (file.Name is not ("project.foxrec" or "project.dogscwin")) title = Path.GetFileNameWithoutExtension(file.Name);
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Span<byte> head = stackalloc byte[8192];
                int n = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                var json = new Utf8JsonReader(head[..n], false, default);
                while (json.Read())
                {
                    if (json.CurrentDepth != 1 || json.TokenType != JsonTokenType.PropertyName) continue;
                    string? name = json.GetString();
                    if (name == "Clips" || !json.Read()) break;
                    if (name == "Title" && json.TokenType == JsonTokenType.String &&
                        json.GetString()?.Trim() is { Length: > 0 and < 512 } label) title = label;
                    if (json.TokenType != JsonTokenType.Number) continue;
                    if (name == "Width") json.TryGetInt32(out width);
                    if (name == "Height") json.TryGetInt32(out height);
                    if (name == "Duration") json.TryGetDouble(out duration);
                }
            }
            catch (JsonException) { /* Leave a damaged project available to version recovery. */ }
        }
        var stamp = file.LastWriteTimeUtc;
        if (saved != null && saved.Opened > stamp) stamp = saved.Opened;
        return new(manifest, title, stamp, saved?.Pinned == true, recoverable, width, height,
            duration is > 0 and < 1e9 ? duration : 0);
    }

    internal List<RecentProject> Scan(string root, CancellationToken token)
    {
        List<Visit> visits;
        lock (gate) visits = Read();
        var found = new Dictionary<string, RecentProject>(Paths);
        void Add(string path, Visit? visit = null)
        {
            token.ThrowIfCancellationRequested();
            if (found.ContainsKey(path)) return;
            try
            {
                if (Inspect(path, visit) is { } item) found[path] = item;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        foreach (var visit in visits)
        {
            // Do not contact previously used network shares on startup.
            if (!visit.File.StartsWith(@"\\", StringComparison.Ordinal)) Add(visit.File, visit);
        }
        try
        {
            var directory = new DirectoryInfo(root);
            if (directory.Exists)
                foreach (var folder in directory.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true }))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Regular(folder)) continue;
                    string manifest = Path.Combine(folder.FullName, "project.foxrec");
                    string legacy = Path.Combine(folder.FullName, "project.dogscwin");
                    if (!File.Exists(manifest) && File.Exists(legacy)) manifest = legacy;
                    Add(manifest);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return found.Values.OrderByDescending(v => v.Pinned).ThenByDescending(v => v.Seen)
            .ThenBy(v => v.File, Paths).ToList();
    }
}

public sealed partial class Project
{
    internal static Project RecoverRecording(string folder)
    {
        if (File.Exists(Path.Combine(folder, "project.dogscwin")) || File.Exists(Path.Combine(folder, "project.foxrec")))
            throw new IOException(L.Text("项目已存在，请刷新列表后打开。", "Project already exists. Refresh the list to open it."));
        // Refuse a still-open writer, and make final publication create-only.
        using var media = new FileStream(Path.Combine(folder, "screen.mp4"), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (media.Length == 0) throw new InvalidDataException(L.Text("录制文件为空。", "The recording is empty."));
        return Create(folder, recorded: true, recover: true);
    }
}
