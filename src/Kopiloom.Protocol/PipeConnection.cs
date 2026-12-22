using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace Kopiloom.Protocol;

/// <summary>Sends and receives <see cref="Message"/>s on a pipe, each as a 4-byte little-endian length and UTF-8 JSON.</summary>
public sealed class PipeConnection(PipeStream pipe) : IDisposable
{
    const int MaxMessage = 16 << 20;

    readonly SemaphoreSlim writeLock = new(1, 1);

    /// <summary>The agent's pipe for the current Windows user, or <c>KOPILOOM_PIPE</c> when set.</summary>
    public static string PipeName =>
        Environment.GetEnvironmentVariable("KOPILOOM_PIPE") is { Length: > 0 } custom
            ? custom
            : "Kopiloom-" + WindowsIdentity.GetCurrent().User!.Value;

    public bool IsConnected => pipe.IsConnected;

    public async Task SendAsync(Message message, CancellationToken ct = default)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Default.Message);
        byte[] frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(frame, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    /// <returns>The next message, or null when the other end has closed the pipe.</returns>
    public async Task<Message?> ReceiveAsync(CancellationToken ct = default)
    {
        byte[] header = new byte[4];
        if (!await ReadExactlyAsync(header, ct).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxMessage) throw new InvalidDataException($"A message of {length} bytes is not valid.");
        byte[] body = new byte[length];
        if (!await ReadExactlyAsync(body, ct).ConfigureAwait(false)) return null;
        return JsonSerializer.Deserialize(body, ProtocolJson.Default.Message);
    }

    async Task<bool> ReadExactlyAsync(byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await pipe.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public void Dispose()
    {
        pipe.Dispose();
        writeLock.Dispose();
    }
}
