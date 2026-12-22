using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Win32;

namespace Kopiloom.Protocol;

/// <summary>A connection to the agent that sends requests and receives responses and snapshot events.</summary>
public sealed class AgentClient : IDisposable
{
    readonly PipeConnection connection;
    readonly ConcurrentDictionary<int, TaskCompletionSource<Response>> pending = new();
    readonly CancellationTokenSource closing = new();
    readonly Task reader;
    int nextId;

    /// <summary>Raised on a background thread for every snapshot event.</summary>
    public event Action<SnapshotEvent>? Snapshot;

    /// <summary>Completes when the agent closes the connection.</summary>
    public Task Disconnected => reader;

    AgentClient(PipeStream pipe)
    {
        connection = new PipeConnection(pipe);
        reader = Task.Run(ReadLoopAsync);
    }

    /// <param name="pipeName">The agent's pipe; <see cref="PipeConnection.PipeName"/> when null.</param>
    /// <exception cref="TimeoutException">No agent answered within the timeout.</exception>
    public static async Task<AgentClient> ConnectAsync(TimeSpan timeout, string? pipeName = null, CancellationToken ct = default)
    {
        var pipe = new NamedPipeClientStream(".", pipeName ?? PipeConnection.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
        return new AgentClient(pipe);
    }

    public async Task<T> RequestAsync<T>(Request request, CancellationToken ct = default) where T : Response
    {
        int id = Interlocked.Increment(ref nextId);
        var answer = new TaskCompletionSource<Response>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = answer;
        await connection.SendAsync(request with { Id = id }, ct).ConfigureAwait(false);
        var response = await answer.Task.WaitAsync(ct).ConfigureAwait(false);
        return response switch
        {
            T expected => expected,
            ErrorResponse error => throw new AgentException(error.Message),
            _ => throw new InvalidDataException($"The agent answered {response.GetType().Name} to {request.GetType().Name}."),
        };
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (await connection.ReceiveAsync(closing.Token).ConfigureAwait(false) is { } message)
            {
                if (message is SnapshotEvent snapshot) Snapshot?.Invoke(snapshot);
                else if (message is Response response && pending.TryRemove(response.Id, out var answer)) answer.TrySetResult(response);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            foreach (var answer in pending.Values) answer.TrySetException(new AgentException("The connection to the Kopiloom agent closed."));
            pending.Clear();
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        connection.Dispose();
        closing.Dispose();
    }
}

public sealed class AgentException(string message) : Exception(message);

/// <summary>Finds and starts <c>Kopiloom.Agent.exe</c>, and turns starting it at logon on or off.</summary>
public static class AgentProcess
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "Kopiloom";

    /// <summary>Next to the running program, or <c>KOPILOOM_AGENT</c> when set.</summary>
    public static string ExePath =>
        Environment.GetEnvironmentVariable("KOPILOOM_AGENT") is { Length: > 0 } custom
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "Kopiloom.Agent.exe");

    /// <summary>Connects to the agent, starting it first if it is not running.</summary>
    public static async Task<AgentClient> ConnectOrStartAsync(CancellationToken ct = default)
    {
        try
        {
            return await AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(300), ct: ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { }

        if (!File.Exists(ExePath))
            throw new FileNotFoundException($"The Kopiloom agent is not running, and {ExePath} was not found to start it.", ExePath);

        // Started through the shell so it inherits none of this process's handles: an inherited
        // console or pipe handle would stay open for as long as the agent runs.
        using (Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })) { }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            try
            {
                return await AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(500), ct: ct).ConfigureAwait(false);
            }
            catch (TimeoutException) when (DateTime.UtcNow < deadline) { }
        }
    }

    public static bool AutostartEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
    }

    /// <summary>Starts the agent at logon with <c>--logon</c>, which waits a little before resuming jobs.</summary>
    public static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunValue, $"\"{ExePath}\" --logon");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}

/// <summary>Bytes per second over a sliding window.</summary>
public sealed class SpeedMeter(TimeSpan window)
{
    readonly Queue<(DateTime Time, long Bytes)> samples = new();

    public double Sample(long totalBytes)
    {
        var now = DateTime.UtcNow;
        samples.Enqueue((now, totalBytes));
        while (samples.Count > 2 && now - samples.Peek().Time > window) samples.Dequeue();
        var (firstTime, firstBytes) = samples.Peek();
        double seconds = (now - firstTime).TotalSeconds;
        return seconds > 0.5 ? Math.Max(0, totalBytes - firstBytes) / seconds : 0;
    }
}
