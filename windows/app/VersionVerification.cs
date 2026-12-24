using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    internal static string CheckVersions(Project sample, string folder)
    {
        string root = Path.Combine(folder, "旧版恢复");
        Directory.CreateDirectory(root);
        File.Copy(sample.Media, Path.Combine(root, "screen.mp4"));
        var p = Project.Create(root);
        var ct = CancellationToken.None;
        for (int i = 1; i < 24; i++)
        {
            p.Title = $"Version {i}";
            Check(p.SaveDocument(ct, true), "history unavailable");
        }
        var versions = Project.Versions(p.ProjectFile);
        Check(versions.Count is >= 3 and <= 12 && Project.ReadVersion(p.ProjectFile, versions[0]).Title == "Version 22",
            "revision ordering or retention");
        p.SaveDocument(ct, true);
        Check(Project.Versions(p.ProjectFile).SequenceEqual(versions), "identical save added a duplicate revision");
        p.Title = "uncommitted";
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { p.SaveDocument(cancel.Token, true); throw new Exception("Cancelled write succeeded"); }
        catch (OperationCanceledException) { }
        Check(Project.Open(p.ProjectFile).Title == "Version 23", "cancelled save changed project");
        File.WriteAllText(p.ProjectFile, "{truncated");
        var rescued = Project.RecoverVersion(p.ProjectFile, versions[0]);
        Check(rescued.ProjectFile != p.ProjectFile && File.ReadAllText(p.ProjectFile) == "{truncated" &&
            Project.Open(rescued.ProjectFile).Title == "Version 22" && !Directory.EnumerateFiles(root, "*.tmp").Any(), "recovery wrote to original");
        if (OperatingSystem.IsWindows())
        {
            // FileShare.Read deliberately denies rename. Cancellation during
            // a failed publication must leave the original and history alone.
            string held = rescued.ProjectFile;
            var initial = File.ReadAllBytes(held);
            rescued.Title = "Reader contention";
            var oldVersions = Project.Versions(held).Count;
            using (var hold = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var deadline = new CancellationTokenSource(75))
            {
                try { rescued.SaveDocument(deadline.Token, true); throw new Exception("Locked save should have been cancelled"); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            }
            Check(File.ReadAllBytes(held).SequenceEqual(initial) && Project.Versions(held).Count == oldVersions &&
                !Directory.EnumerateFiles(root, "*.tmp").Any(), "cancelled save left stale data");
            using var blocker = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = new Thread(() => { Thread.Sleep(85); blocker.Dispose(); });
            release.Start();
            try { Check(rescued.SaveDocument(ct, true), "locked version unavailable"); }
            finally { release.Join(); }
            Check(Project.Open(held).Title == "Reader contention" && Project.Versions(held).Count == oldVersions + 1,
                "retry must persist the new state and journal exactly once");
        }
        var history = new EditHistory();
        var longEdit = sample.Snapshot();
        longEdit.Captions = Enumerable.Range(0, 3000).Select(i => new Caption(i * .01, (i + 1) * .01, $"字幕 {i} · Caption number {i}")).ToList();
        long uncompressed = 0;
        for (int i = 1; i <= 40; ++i)
        {
            longEdit.Title = "edit-" + i;
            byte[] state = JsonSerializer.SerializeToUtf8Bytes(longEdit);
            uncompressed += state.Length;
            history.Push(state);
        }
        long bytes = history.Bytes;
        Check(history.Count == 40 && bytes < uncompressed / 2, "undo compression ineffective");
        for (int i = 40; i >= 1; --i)
        {
            var version = JsonSerializer.Deserialize<Project>(history.Peek())!;
            Check(version.Title == "edit-" + i && version.Captions.Count == 3000 &&
                version.Captions[^1] == longEdit.Captions[^1], "lossy undo state");
            history.Pop();
        }
        Check(history.Bytes == 0 && history.Count == 0, "history did not release frames");
        for (int i = 0; i < 400; i++) history.Push(BitConverter.GetBytes(i));
        Check(history.Count == 256 && BitConverter.ToInt32(history.Peek()) == 399, "history retention");
        return $"version rotation, reader contention, unchanged and cancelled saves, non-destructive recovery. 40x3000 cues {uncompressed} to {bytes} bytes ({bytes * 100d / uncompressed:0.0}% retained)";
    }
}
