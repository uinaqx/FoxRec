using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace DogSC;

// Each step stores an independent UTF-8 snapshot. Avoid retaining an entire
// UTF-16 project for every slider gesture on a caption-heavy timeline.
internal sealed class EditHistory
{
    readonly record struct Frame(byte[] Data, int Length, long Id);
    readonly LinkedList<Frame> steps = new();
    internal int Count => steps.Count;
    internal long Bytes { get; private set; }
    internal long Serial { get; private set; }
    internal long? Head => steps.Last?.Value.Id;
    internal void Clear() { steps.Clear(); Bytes = 0; }
    internal void Push(byte[] input)
    {
        byte[] data = input;
        if (input.Length >= 4096)
        {
            byte[] temp = ArrayPool<byte>.Shared.Rent(input.Length);
            try
            {
                if (BrotliEncoder.TryCompress(input, temp, out int length, quality: 1, window: 18) && length < input.Length)
                    data = temp.AsSpan(0, length).ToArray();
            }
            finally { ArrayPool<byte>.Shared.Return(temp); }
        }
        steps.AddLast(new Frame(data, input.Length, ++Serial));
        Bytes += data.Length;
        while (Count > 1 && (Count > 256 || Bytes > 96 * 1024 * 1024))
        {
            Bytes -= steps.First!.Value.Data.Length;
            steps.RemoveFirst();
        }
    }
    internal byte[] Peek()
    {
        var entry = steps.Last?.Value ?? throw new InvalidOperationException("Empty history");
        if (entry.Length == entry.Data.Length) return entry.Data;
        var dest = GC.AllocateUninitializedArray<byte>(entry.Length);
        if (!BrotliDecoder.TryDecompress(entry.Data, dest, out int written) || written != dest.Length)
            throw new InvalidDataException("Invalid undo state");
        return dest;
    }
    internal void Pop()
    {
        Bytes -= steps.Last!.Value.Data.Length;
        steps.RemoveLast();
    }
}
