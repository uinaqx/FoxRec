using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static string CopySignature(string path, CancellationToken ct)
    {
        using var probe = Tools.Start("ffprobe", ["-v", "error", "-select_streams", "v:0",
            "-show_packets", "-show_data_hash", "sha256", "-show_entries", "packet=pts_time,data_hash", "-of", "csv=p=0", path], output: true);
        using var stop = ct.Register(() => Tools.Kill(probe));
        var errors = probe.StandardError.ReadToEndAsync();
        string signature = probe.StandardOutput.ReadToEnd();
        probe.WaitForExit();
        ct.ThrowIfCancellationRequested();
        Check(probe.ExitCode == 0 && signature.Contains("SHA256:"), "missing video signature " + errors.GetAwaiter().GetResult());
        return signature;
    }

    static string VerifyOriginal(Project project, Guid id, string file, bool audio, CancellationToken ct)
    {
        string path = Path.Combine(project.SourceFolder(id), "screen.mp4");
        var signature = CopySignature(path, ct);
        double progress = -1;
        var clock = Stopwatch.StartNew();
        Media.SaveOriginal(project, id, file, audio, false, ct, value => progress = value);
        clock.Stop();
        var result = Imports.Inspect(file, ct);
        Check(progress == 1 && result.Audio == audio && CopySignature(file, ct) == signature,
            "original export changed a compressed packet or presentation timestamp");
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                Media.SaveOriginal(project, id, file, false, false, cancel.Token, _ => cancel.Cancel());
                throw new Exception("cancelled MP4 replaced its destination");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        Check(CopySignature(file, ct) == signature && Imports.Inspect(file, ct).Audio == audio, "cancelled MP4 not preserved");
        try { Media.SaveOriginal(project, id, path, false, false, ct, _ => { }); throw new Exception("allowed replacement of original"); }
        catch (IOException) { }
        Check(CopySignature(path, ct) == signature, "source changed");
        return $"original MP4 {result.Width}x{result.Height}, {result.Duration:0.000} s in {clock.Elapsed.TotalMilliseconds:0} ms, " +
            $"unchanged video packets and PTS, audio={audio}, cancellation and source protection";
    }
}
