using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kopiloom.Core;

/// <summary>Native memory aligned to <see cref="Alignment"/>, as unbuffered I/O requires.</summary>
sealed unsafe class AlignedBuffer : MemoryManager<byte>
{
    public const int Alignment = 4096;

    readonly byte* pointer;
    readonly int length;

    public AlignedBuffer(int length)
    {
        this.length = length;
        pointer = (byte*)NativeMemory.AlignedAlloc((nuint)length, Alignment);
    }

    public int Length => length;

    public override Span<byte> GetSpan() => new(pointer, length);

    public override MemoryHandle Pin(int elementIndex = 0) => new(pointer + elementIndex);

    public override void Unpin() { }

    protected override void Dispose(bool disposing) => NativeMemory.AlignedFree(pointer);
}

/// <summary>Copies one large file into its part file from a given offset, reporting each durable offset.</summary>
sealed class LargeFileCopier(EngineSettings settings) : IDisposable
{
    /// <remarks>Windows only accepts this flag through <c>CreateFile</c>; .NET passes it through unchanged.</remarks>
    const FileOptions NoBuffering = (FileOptions)0x20000000;

    readonly ConcurrentBag<AlignedBuffer> pool = [];

    AlignedBuffer Rent() => pool.TryTake(out var b) ? b : new AlignedBuffer(settings.ChunkSize);

    void Return(AlignedBuffer b) => pool.Add(b);

    public static long RoundUp(long value) => (value + AlignedBuffer.Alignment - 1) / AlignedBuffer.Alignment * AlignedBuffer.Alignment;

    /// <param name="start">Offset to continue from: 0, or a durable offset, which is always a multiple of the chunk size.</param>
    /// <param name="checkpoint">Called after the part file is flushed up to the given offset.</param>
    /// <param name="progress">Called with the number of bytes written by each chunk.</param>
    public async Task CopyAsync(string source, string part, long length, long start, DateTime creationUtc, DateTime lastWriteUtc,
        Func<long, Task> checkpoint, Action<long> progress, CancellationToken ct)
    {
        using var src = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var dst = File.OpenHandle(part, start > 0 ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | NoBuffering);

        if (start == 0)
            RandomAccess.SetLength(dst, RoundUp(length));

        int chunk = settings.ChunkSize;
        var reads = new Queue<(Task<int> Task, AlignedBuffer Buffer, long Offset)>();
        long nextRead = start;
        long durable = start;
        var sinceCheckpoint = Stopwatch.StartNew();

        void FillReads()
        {
            while (reads.Count < settings.ReadAhead && nextRead < length)
            {
                var buffer = Rent();
                int want = (int)Math.Min(chunk, length - nextRead);
                reads.Enqueue((ReadFullAsync(src, buffer, want, nextRead, ct), buffer, nextRead));
                nextRead += chunk;
            }
        }

        try
        {
            FillReads();
            while (reads.Count > 0)
            {
                var (task, buffer, offset) = reads.Dequeue();
                int n;
                try
                {
                    n = await task.ConfigureAwait(false);
                    if (n < (int)Math.Min(chunk, length - offset))
                        throw new SourceChangedException();

                    int writeLength = (int)RoundUp(n);
                    buffer.GetSpan()[n..writeLength].Clear();
                    await RandomAccess.WriteAsync(dst, buffer.Memory[..writeLength], offset, ct).ConfigureAwait(false);
                }
                finally
                {
                    Return(buffer);
                }
                progress(n);
                FillReads();

                long written = offset + n;
                bool last = written >= length;
                if (!last && (written - durable >= settings.CheckpointBytes || sinceCheckpoint.Elapsed >= settings.CheckpointInterval))
                {
                    Native.Flush(dst);
                    durable = written;
                    await checkpoint(durable).ConfigureAwait(false);
                    sinceCheckpoint.Restart();
                }
            }

            RandomAccess.SetLength(dst, length);
            File.SetCreationTimeUtc(dst, creationUtc);
            File.SetLastWriteTimeUtc(dst, lastWriteUtc);
            Native.Flush(dst);
        }
        finally
        {
            while (reads.Count > 0)
            {
                var (task, buffer, _) = reads.Dequeue();
                try { await task.ConfigureAwait(false); } catch { }
                Return(buffer);
            }
        }
    }

    public void Dispose()
    {
        while (pool.TryTake(out var b)) ((IDisposable)b).Dispose();
    }

    static async Task<int> ReadFullAsync(SafeFileHandle handle, AlignedBuffer buffer, int want, long offset, CancellationToken ct)
    {
        int total = 0;
        while (total < want)
        {
            int n = await RandomAccess.ReadAsync(handle, buffer.Memory[total..want], offset + total, ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}

/// <summary>The source file's size or contents changed while it was being copied.</summary>
sealed class SourceChangedException() : IOException("The source file changed while it was being copied.");
