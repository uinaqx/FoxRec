using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DogSC;

// Own only the media tools launched by this instance of FoxRec. A private
// job releases blocked pipe readers/writers even if WPF exits before their
// pending preview continuations run. The recorder finalizes independently.
internal sealed class MediaWorkers : IDisposable
{
    const uint KillOnJobClose = 0x2000;
    const int ExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint size);
    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    readonly SafeFileHandle? owner;

    internal MediaWorkers()
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = CreateJobObjectW(0, 0);
        var limits = new ExtendedLimits { Flags = KillOnJobClose };
        if (handle.IsInvalid || !SetInformationJobObject(handle, ExtendedLimitInformation, ref limits,
            (uint)Marshal.SizeOf<ExtendedLimits>()))
        {
            handle.Dispose();
            return;
        }
        owner = handle;
    }

    internal Process Start(ProcessStartInfo info, out bool attached)
    {
        var worker = Process.Start(info) ?? throw new IOException(info.FileName);
        // Some managed desktops prohibit nested jobs. Normal cancellation
        // and explicit disposal still work in those environments.
        attached = owner != null && !owner.IsClosed && AssignProcessToJobObject(owner, worker.SafeHandle);
        return worker;
    }

    public void Dispose() => owner?.Dispose();
}

internal static partial class Verification
{
    internal static void VerifyWorkerExit()
    {
        // Deliberately leave FFmpeg waiting for stdin, then simulate the
        // editor relinquishing its last job handle with no cancellation.
        using var workers = new MediaWorkers();
        var info = Tools.MediaStartInfo("ffmpeg", ["-nostdin", "-v", "error", "-f", "rawvideo",
            "-video_size", "16x16", "-pix_fmt", "bgra", "-i", "pipe:0", "-f", "null", "-"], true, false);
        using var worker = workers.Start(info, out bool attached);
        try
        {
            Check(attached, "Windows could not attach media tool to a job");
            worker.StandardInput.BaseStream.Write(new byte[16 * 16 * 4]);
            worker.StandardInput.BaseStream.Flush();
            Check(!worker.WaitForExit(150), "test worker exited before handle close");
            workers.Dispose();
            Check(worker.WaitForExit(5000), "media worker survived the editor job");
        }
        finally { Tools.Kill(worker); }
        // Start the same blocked encoder under its own inactivity guard.
        // Explicit pulses keep it alive, then silence must kill the worker.
        using var waiting = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-f", "rawvideo",
            "-video_size", "16x16", "-pix_fmt", "bgra", "-i", "pipe:0", "-f", "null", "-"], input: true);
        try
        {
            using var activity = new ExportActivity(waiting, null, 850);
            for (int i = 0; i < 5; ++i)
            {
                activity.Pulse();
                Check(!waiting.WaitForExit(220), "active export was stopped");
            }
            Check(waiting.WaitForExit(8000) && activity.Expired, "stalled writer was not stopped");
            try { activity.ThrowIfExpired(default); throw new Exception("no timeout error"); }
            catch (System.IO.IOException) { }
        }
        finally { Tools.Kill(waiting); }
    }
}
