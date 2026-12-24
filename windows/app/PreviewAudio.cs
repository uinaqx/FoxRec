using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace DogSC;

// Keep one playing window and one ahead. The extra handles on either
// side give ducking, normalization and fades context at a window boundary.
// The player's source time is always derived from the video clock.
internal sealed class PreviewAudio : IAsyncDisposable
{
    internal readonly record struct Span(double Begin, double End, double From, double To)
    {
        internal double Duration => To - From;
        internal double Local(double playhead) => Math.Clamp(playhead - From, 0, Duration);
    }
    internal static Span Range(double start, double length, bool initial)
    {
        double end = Math.Min(length, start + (initial ? 12 : 24));
        if (length - end < .5) end = length;
        return new(start, end, Math.Max(0, start - 1.2), Math.Min(length, end + .6));
    }
    sealed record Window(Span Region, string File, MediaPlayer Player);
    readonly DirectoryInfo folder;
    readonly Project project;
    readonly double duration;
    readonly double? repeatFrom;
    readonly CancellationTokenSource cancel;
    readonly CancellationToken token;
    Task<Window>? preparing;
    Window? current;
    bool started;
    int index;
    internal double End => current?.Region.End ?? 0;
    internal string Location => folder.FullName;

    internal PreviewAudio(Project p, double playhead, CancellationToken ct, double? loopEnd = null)
    {
        folder = Directory.CreateTempSubdirectory("FoxRec-preview-");
        project = p; duration = loopEnd ?? p.Length;
        repeatFrom = loopEnd == null ? null : playhead;
        cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); token = cancel.Token;
        preparing = Prepare(Range(playhead, duration, true));
    }
    async Task<Window> Prepare(Span span)
    {
        int n = index++;
        string dest = Path.Combine(folder.FullName, n + ".wav");
        await Task.Run(() =>
        {
            var scratch = folder.CreateSubdirectory($"parts-{n}");
            try { AudioMix.Render(project, dest, scratch.FullName, span.Duration, token, span.From); }
            finally { try { scratch.Delete(true); } catch (IOException) { } }
        }, token);
        token.ThrowIfCancellationRequested();
        var player = new MediaPlayer { Volume = 1 };
        try
        {
            player.Open(new Uri(dest));
            player.Position = TimeSpan.FromSeconds(span.Local(span.Begin));
            return new(span, dest, player);
        }
        catch { player.Close(); throw; }
    }
    // WPF may release its native file handle a few ticks after Close().
    // Retry just this operation's owned files, never scan the temp directory.
    internal static async Task Remove(string location, bool directory = false)
    {
        for (int attempt = 0; attempt < 7; attempt++)
        {
            if (attempt > 0) await Task.Delay(24 << (attempt - 1));
            try
            {
                if (directory)
                {
                    if (Directory.Exists(location)) Directory.Delete(location, recursive: true);
                    if (!Directory.Exists(location)) return;
                }
                else
                {
                    File.Delete(location);
                    if (!File.Exists(location)) return;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    static void Release(Window? window)
    {
        if (window == null) return;
        window.Player.Close();
        _ = Remove(window.File);
    }
    internal async Task Advance()
    {
        if (preparing == null) return;
        var prepared = await preparing;
        token.ThrowIfCancellationRequested();
        Release(current); current = prepared; started = false;
        preparing = End < duration - .000001 ? Prepare(Range(End, duration, false)) :
            repeatFrom is { } start ? Prepare(Range(start, duration, true)) : null;
    }
    internal void Sync(double time, bool force)
    {
        if (current == null || token.IsCancellationRequested) return;
        var player = current.Player;
        if (!player.NaturalDuration.HasTimeSpan) return;
        double position = current.Region.Local(time);
        if (started && !force && Math.Abs(player.Position.TotalSeconds - position) <= .12) return;
        player.Position = TimeSpan.FromSeconds(position); player.Play(); started = true;
    }
    public async ValueTask DisposeAsync()
    {
        cancel.Cancel();
        Release(current); current = null;
        if (preparing != null)
            try { Release(await preparing); }
            catch (Exception) { /* A cancelled read-ahead never owns the active output. */ }
        await Remove(folder.FullName, directory: true);
        cancel.Dispose();
    }
}
