using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DogSC;

// Conversations never enter a .foxrec file or an exported archive. Persistence
// is opt-in per project and bound to the current Windows user's DPAPI profile.
internal sealed record AssistantTurn(string Question, string Reply, string Engine, DateTimeOffset Time, string[] Actions);
internal sealed record AssistantThread(Guid Id, List<AssistantTurn> Turns)
{
    public string Title => Turns.FirstOrDefault()?.Question.ReplaceLineEndings(" ") ?? "";
}
internal sealed class AssistantHistory
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "Conversations");
    readonly string path;
    readonly byte[] scope;
    internal List<AssistantThread> Threads { get; private set; } = [];
    internal AssistantThread Active => Threads[0];
    internal bool Remember { get; private set; }
    internal string? Error { get; private set; }

    internal AssistantHistory(string project, string? folder = null)
    {
        scope = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant()));
        path = Path.Combine(folder ?? Root, Convert.ToHexString(scope) + ".bin");
        if (File.Exists(path))
        {
            try
            {
                if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("Local history too large");
                var data = ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(path)), scope, DataProtectionScope.CurrentUser);
                var items = JsonSerializer.Deserialize<List<AssistantThread>>(data) ?? [];
                if (items.Any(t => t?.Turns == null || t.Turns.Any(a => a?.Question == null || a.Reply == null || a.Actions == null)))
                    throw new InvalidDataException("Invalid local history");
                Threads = items;
                Remember = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException or InvalidDataException)
            { Error = L.Text("无法读取本机历史，正在使用临时对话。", "Local history unavailable. Using a temporary chat."); }
        }
        if (Threads.Count == 0) Threads.Add(new(Guid.NewGuid(), []));
    }

    internal void SetPersistence(bool remember)
    {
        if (!remember)
        {
            if (File.Exists(path)) File.Delete(path);
            Remember = false; Error = null;
            return;
        }
        Remember = true;
        Save();
    }
    void Save()
    {
        if (!Remember) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.SerializeToUtf8Bytes(Threads);
            var bytes = ProtectedData.Protect(json, scope, DataProtectionScope.CurrentUser);
            Project.SaveJson(path, Convert.ToBase64String(bytes));
            Error = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Error = L.Text("无法保存本机历史。", "Could not save local chat history.");
        }
    }
    internal void New()
    {
        if (Active.Turns.Count == 0) return;
        Threads.Insert(0, new(Guid.NewGuid(), []));
        if (Threads.Count > 20) Threads.RemoveRange(20, Threads.Count - 20);
        Save();
    }
    internal void Select(Guid id)
    {
        if (Threads.Find(t => t.Id == id) is not { } thread || thread == Active) return;
        Threads.RemoveAll(t => t.Turns.Count == 0 || t.Id == id);
        Threads.Insert(0, thread);
        Save();
    }
    internal void DeleteCurrent()
    {
        Threads.RemoveAt(0);
        if (Threads.Count == 0) Threads.Add(new(Guid.NewGuid(), []));
        Save();
    }
    internal void Add(string request, string reply, string engine, string[]? actions = null)
    {
        static string Cap(string value, int limit) => value.Length <= limit ? value : value[..limit] + "…";
        var entries = Active.Turns;
        entries.Add(new(Cap(request, 2400), Cap(reply, 2400), engine, DateTimeOffset.Now, actions?.Take(32).Select(s => Cap(s, 120)).ToArray() ?? []));
        if (entries.Count > 60) entries.RemoveAt(0);
        while (Threads.Sum(t => t.Turns.Count) > 180)
        {
            if (Threads[^1].Turns.Count <= 1) Threads.RemoveAt(Threads.Count - 1);
            else Threads[^1].Turns.RemoveAt(0);
        }
        Save();
    }
}
