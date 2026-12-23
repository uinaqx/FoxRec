using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DogSC;

internal static partial class Speech
{
    // The isolated process receives short mono PCM blocks over a pipe.
    // No script, path, device, network connection or persistent transcript.
    internal static int PromptWorker(string language)
    {
        try
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            try { using var self = Process.GetCurrentProcess(); self.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (System.ComponentModel.Win32Exception) { }
            using var reader = new BinaryReader(Console.OpenStandardInput());
            using var writer = new BinaryWriter(Console.OpenStandardOutput());
            using var engine = Recognizer(language, "transcribe", 1);
            while (true)
            {
                int n = reader.ReadInt32();
                if (n is < 1 or > 8 * Rate) return 2;
                float[] samples = new float[n];
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
                string transcript = Decode(engine, samples).Text;
                var response = Encoding.UTF8.GetBytes(transcript);
                writer.Write(response.Length); writer.Write(response); writer.Flush();
            }
        }
        catch (EndOfStreamException) { return 0; }
        catch (Exception) { return 1; }
    }
}

// Consume only the already enabled mic.wav, starting at the live edge.
// Each read releases its file handle before inference and the native writer
// can still replace/trim the tail. Never fall back to a default device.
internal sealed class PromptSpeech
{
    const int Frame = 320, Bytes = Frame * 12; // 20 ms at 16 kHz from 48 kHz, stereo s16
    const int Header = 80; // native/tracks.cpp Wave with JUNK/ds64 reservation
    readonly byte[] block = new byte[Bytes * 50];
    readonly float[] phrase = new float[7 * 16000];
    readonly int stride;
    int size, quiet, sent, active;
    bool first = true;
    internal PromptSpeech(string language) => stride = (language == "zh" ? 36 : 78) * Frame;

    void Reset()
    {
        size = quiet = sent = active = 0;
        first = true;
    }

    // Bounded partial hypotheses. An energy gate avoids decoding empty
    // rooms continuously and keeps some context before the start of speech.
    internal void Feed(ReadOnlySpan<byte> data, Action<ReadOnlyMemory<float>, bool> recognize)
    {
        if (data.Length != Bytes) throw new InvalidDataException();
        var input = MemoryMarshal.Cast<byte, short>(data);
        double energy = 0;
        for (int i = 0; i < Frame; ++i)
        {
            int k = i * 6;
            float sample = (input[k] + input[k+1] + input[k+2] + input[k+3] + input[k+4] + input[k+5]) / (6f * 32768f);
            phrase[size++] = sample;
            energy += sample * sample;
        }
        if (energy > Frame * .0025 * .0025) { quiet = 0; active++; }
        else ++quiet;
        if (active == 0 && size > 6 * Frame)
        {
            Array.Copy(phrase, Frame, phrase, 0, 6 * Frame);
            size = 6 * Frame;
        }
        bool final = quiet >= 20 || size == phrase.Length;
        if (active >= 7 && (final || size - sent >= stride))
        {
            recognize(phrase.AsMemory(0, size), first);
            first = false;
            sent = size;
        }
        if (final) Reset();
    }

    internal static long Begin(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? Header + Math.Max(0, (info.Length - Header) / 4) * 4 : Header;
    }

    internal long Read(string path, long at, Action<ReadOnlyMemory<float>, bool> ready, CancellationToken token)
    {
        long end = Begin(path);
        if (end < at + Bytes) return at;
        // A slow model must never build up an unbounded queue while filming.
        if (end - at > 8 * 192000L) { at = end - 3 * 192000L; Reset(); }
        Span<byte> header = stackalloc byte[Header];
        while (end >= at + Bytes)
        {
            token.ThrowIfCancellationRequested();
            int take = (int)Math.Min(block.Length / Bytes, (end - at) / Bytes) * Bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                file.ReadExactly(header);
                if (!header[48..52].SequenceEqual("fmt "u8) || !header[72..76].SequenceEqual("data"u8) ||
                    BinaryPrimitives.ReadInt32LittleEndian(header[56..]) != 0x20001 ||
                    BinaryPrimitives.ReadInt32LittleEndian(header[60..]) != 48000 ||
                    BinaryPrimitives.ReadInt16LittleEndian(header[70..]) != 16) throw new InvalidDataException();
                file.Position = at;
                file.ReadExactly(block.AsSpan(0, take));
            }
            at += take;
            for (int i = 0; i < take; i += Bytes) Feed(block.AsSpan(i, Bytes), ready);
        }
        return at;
    }

    internal static void Follow(string path, string language, Action<string, bool> update, CancellationToken token, Action? listening = null)
    {
        var config = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FoxRec.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), ArgumentList = { "--follow", language }
        };
        var input = new PromptSpeech(language);
        long offset = Begin(path);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(config) ?? throw new IOException();
        using var cancel = token.Register(() => Tools.Kill(process));
        try
        {
            var toWorker = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true);
            var fromWorker = new BinaryReader(process.StandardOutput.BaseStream, Encoding.UTF8, leaveOpen: true);
            void Decode(ReadOnlyMemory<float> audio, bool first)
            {
                token.ThrowIfCancellationRequested();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                using var stop = deadline.Token.Register(() => Tools.Kill(process));
                toWorker.Write(audio.Length);
                toWorker.Write(MemoryMarshal.AsBytes(audio.Span));
                toWorker.Flush();
                int length = fromWorker.ReadInt32();
                if (length is < 0 or > 65536) throw new InvalidDataException();
                byte[] bytes = new byte[length];
                fromWorker.BaseStream.ReadExactly(bytes);
                token.ThrowIfCancellationRequested();
                update(Encoding.UTF8.GetString(bytes), first);
            }
            listening?.Invoke();
            var idle = Stopwatch.StartNew();
            while (!token.WaitHandle.WaitOne(120))
            {
                if (process.HasExited || idle.Elapsed.TotalSeconds > 10) throw new IOException();
                long next = input.Read(path, offset, Decode, token);
                if (next != offset) idle.Restart();
                offset = next;
            }
        }
        finally { Tools.FinishWriter(process); }
    }
}
