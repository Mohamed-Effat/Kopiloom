using Kopiloom.Protocol;
using Microsoft.UI.Dispatching;

namespace Kopiloom.App;

/// <summary>Keeps a connection to the agent, starting it when needed and reconnecting if it stops,
/// and watches every job.</summary>
sealed class AgentConnection(DispatcherQueue ui) : IDisposable
{
    readonly CancellationTokenSource stop = new();
    TaskCompletionSource<AgentClient> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Raised on the UI thread four times a second with every unfinished or just-finished job.</summary>
    public event Action<IReadOnlyList<JobSnapshot>>? Snapshots;

    /// <summary>The jobs of the last snapshot.</summary>
    public IReadOnlyList<JobSnapshot> LatestJobs { get; private set; } = [];

    /// <summary>Raised on the UI thread with a problem reaching the agent, or null once connected.</summary>
    public event Action<string?>? ProblemChanged;

    public void Start() => _ = Task.Run(RunAsync);

    async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            AgentClient? client = null;
            try
            {
                client = await AgentProcess.ConnectOrStartAsync(stop.Token);
                client.Snapshot += e => ui.TryEnqueue(() =>
                {
                    LatestJobs = e.Jobs;
                    Snapshots?.Invoke(e.Jobs);
                });
                await client.RequestAsync<OkResponse>(new WatchRequest(null), stop.Token);
                ready.TrySetResult(client);
                ui.TryEnqueue(() => ProblemChanged?.Invoke(null));
                await client.Disconnected.WaitAsync(stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is IOException or TimeoutException or AgentException or UnauthorizedAccessException)
            {
                string message = e.Message;
                ui.TryEnqueue(() => ProblemChanged?.Invoke(message));
            }
            finally
            {
                client?.Dispose();
            }
            if (ready.Task.IsCompleted) ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try { await Task.Delay(2000, stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sends a request once connected, waiting up to 15 seconds for the connection.</summary>
    public async Task<T> RequestAsync<T>(Request request) where T : Response
    {
        var client = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        return await client.RequestAsync<T>(request);
    }

    /// <summary>Sends a request if connected, ignoring failures.</summary>
    public async Task TrySendAsync(Request request)
    {
        if (!ready.Task.IsCompletedSuccessfully) return;
        try
        {
            await ready.Task.Result.RequestAsync<OkResponse>(request);
        }
        catch (Exception e) when (e is AgentException or IOException or InvalidDataException or ObjectDisposedException) { }
    }

    /// <summary>Disconnects and stops reconnecting, such as before an update stops the agent.</summary>
    public void Dispose() => stop.Cancel();
}
