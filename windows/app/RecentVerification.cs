using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyRecentProjects(string folder, CancellationToken ct)
    {
        var library = Directory.CreateDirectory(Path.Combine(folder, "recent")).FullName;
        var store = new RecentProjects(Path.Combine(folder, "user", "history.json"));
        var outside = Path.Combine(folder, "camera-primary", "project.foxrec");
        var current = Directory.CreateDirectory(Path.Combine(library, "2026 配音")).FullName;
        var old = Directory.CreateDirectory(Path.Combine(library, "legacy")).FullName;
        var take = Directory.CreateDirectory(Path.Combine(library, "中断的录屏")).FullName;
        const string meta = """{"Version":1,"Title":"项目 Search","Width":1920,"Height":1080,"Duration":12.1,"Clips":[]}""";
        string file = Path.Combine(current, "project.foxrec");
        File.WriteAllText(file, meta);
        File.WriteAllText(Path.Combine(current, "project.dogscwin"), meta);
        File.WriteAllText(Path.Combine(old, "project.dogscwin"), "{broken");
        string source = Path.Combine(take, "screen.mp4");
        File.Copy(Path.Combine(folder, "camera-primary", "screen.mp4"), source);
        Check(store.Remember(outside, pinned: true) && store.Remember(outside) && store.Remember(file), "local recent history");
        var rows = store.Scan(library, ct);
        Check(rows.Count == 4 && rows[0].File == outside && rows[0].Pinned && rows.Single(r => r.Matches("SEARCH")) is
            { Width: 1920, Height: 1080, SourceLength: 12.1 } && rows.Single(r => r.Recoverable).Folder == take &&
            rows.Any(r => r.Title == "legacy"), "external, pinned, legacy or damaged file listing");
        // A late save between discovery and recovery must win.
        var destination = Path.Combine(take, "project.foxrec");
        File.WriteAllText(destination, "user project");
        try { Project.RecoverRecording(take); throw new Exception("replaced an existing manifest"); }
        catch (IOException) { }
        Check(File.ReadAllText(destination) == "user project", "take overwrote an existing project");
        File.Delete(destination);
        var restored = Project.RecoverRecording(take);
        byte[] saved = File.ReadAllBytes(destination);
        restored.Title = "Changed after restore";
        try { restored.SaveDocument(ct, false, createOnly: true); throw new Exception("overwrote restored manifest"); }
        catch (IOException) { }
        Check(File.ReadAllBytes(destination).SequenceEqual(saved) && Project.Open(destination).Duration > .9 &&
            store.Scan(library, ct).All(r => !r.Recoverable), "restored recording must be editable");
        store.Clear();
        Check(store.Scan(library, ct).Count == 3 && File.Exists(outside) && File.Exists(file), "history removal touched a project");
    }
}

internal sealed partial class Editor
{
    static async Task VerifyRecentWindow(Project project, string output)
    {
        var root = Directory.CreateDirectory(Path.Combine(output, "recent")).FullName;
        var book = new RecentProjects(Path.Combine(output, "test-history.json"));
        if (!book.Remember(project.ProjectFile, true)) throw new InvalidDataException("Recent project seed");
        for (int i = 0; i < 34; i++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, $"take-{i:D2}")).FullName;
            File.WriteAllText(Path.Combine(folder, "project.foxrec"), $"{{\"Title\":\"Editable {i:D2}\",\"Width\":1280,\"Height\":720,\"Clips\":[]}}");
        }
        var recent = new RecentWindow(root, book);
        recent.Show();
        try
        {
            for (int i = 0; i < 190 && !recent.HasPoster; ++i) await Task.Delay(50);
            if (!recent.HasPoster || recent.Results != 35 || recent.Current?.File != project.ProjectFile)
                throw new Exception("Pinned project, page count or first preview");
            CaptureUi((System.Windows.FrameworkElement)recent.Content, Path.Combine(output, "recent.png"));
            ClickUi(recent, "recent.next");
            if (recent.Current == null || recent.Current.Pinned) throw new Exception("Project page advance");
            ClickUi(recent, "recent.previous");
            recent.Search.Text = "editable 09";
            if (recent.Results != 1 || recent.Current?.Title != "Editable 09") throw new Exception("Project title search");
            ClickUi(recent, "recent.pin");
            for (int i = 0; i < 100 && recent.Current?.Pinned != true; ++i) await Task.Delay(50);
            if (recent.Current?.Pinned != true) throw new Exception("Project pin");
            ClickUi(recent, "recent.open");
            if (recent.Chosen?.Title != "Editable 09" || recent.IsVisible) throw new Exception("Project selection");
        }
        finally { if (recent.IsVisible) recent.Close(); }
    }
}
