using Kopiloom.Protocol;

namespace Kopiloom.Agent;

/// <summary>Requests from Explorer's menu entries. Explorer starts one process per selected item, so items that
/// arrive close together are gathered into one destination picker, one selection or one job.</summary>
sealed class ShellRequests(JobManager manager)
{
    static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(400);
    static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);
    static readonly TimeSpan SameSelection = TimeSpan.FromSeconds(1);

    sealed class PickGroup(JobOperation operation, string first)
    {
        public JobOperation Operation { get; } = operation;
        public List<string> Paths { get; } = [first];
        public DateTime Started { get; } = DateTime.UtcNow;
        public DateTime LastAdded { get; set; } = DateTime.UtcNow;
    }

    readonly Lock sync = new();
    PickGroup? group;
    JobOperation clipOperation;
    readonly List<string> clipPaths = [];
    DateTime clipLastAdded;

    /// <summary>The first item of a group waits until no item has arrived for a moment, and gets every item of the
    /// group; the others are answered at once.</summary>
    public async Task<Response> PickAsync(PickDestinationRequest request)
    {
        string path = Path.GetFullPath(request.Path);
        PickGroup mine;
        lock (sync)
        {
            if (group is { } open && open.Operation == request.Operation)
            {
                if (!open.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)) open.Paths.Add(path);
                open.LastAdded = DateTime.UtcNow;
                return new OkResponse();
            }
            group = mine = new PickGroup(request.Operation, path);
        }
        while (true)
        {
            await Task.Delay(100).ConfigureAwait(false);
            lock (sync)
            {
                var now = DateTime.UtcNow;
                if (now - mine.LastAdded < Quiet && now - mine.Started < Longest) continue;
                if (group == mine) group = null;
                return new PickDestinationResponse(mine.Operation, [.. mine.Paths]);
            }
        }
    }

    public void AddToClipboard(ClipboardRequest request)
    {
        string path = Path.GetFullPath(request.Path);
        lock (sync)
        {
            var now = DateTime.UtcNow;
            if (clipPaths.Count == 0 || clipOperation != request.Operation || now - clipLastAdded > SameSelection)
                clipPaths.Clear();
            clipOperation = request.Operation;
            if (!clipPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) clipPaths.Add(path);
            clipLastAdded = now;
        }
        Log.Write($"Explorer: {(request.Operation == JobOperation.Move ? "cut" : "copied")} {path}.");
    }

    public StartJobResponse Paste(PasteRequest request)
    {
        JobOperation operation;
        List<string> paths;
        lock (sync)
        {
            if (clipPaths.Count == 0)
                throw new InvalidOperationException("There is nothing to paste. Choose files or folders with \"Kopiloom: Copy\" or \"Kopiloom: Cut\" first.");
            operation = clipOperation;
            paths = [.. clipPaths];
        }
        var started = manager.Start(new StartJobRequest(operation, paths, request.Destination));
        if (operation == JobOperation.Move)
            lock (sync) clipPaths.Clear();
        return started;
    }
}
