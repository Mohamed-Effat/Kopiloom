using System.IO.Pipes;
using Kopiloom.Protocol;

namespace Kopiloom.Agent;

/// <summary>Accepts clients on the agent's pipe and answers their requests.</summary>
/// <param name="requestExit">Stops the agent; the argument says whether running jobs stay marked as running.</param>
sealed class PipeServer(JobManager manager, ShellRequests shell, AgentSettings settings, Action<bool> requestExit)
{
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(PipeConnection.PipeName, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                break;
            }
            _ = Task.Run(() => ServeAsync(pipe, ct), CancellationToken.None);
        }
    }

    async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var connection = new PipeConnection(pipe);
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            while (await connection.ReceiveAsync(closed.Token).ConfigureAwait(false) is Request request)
            {
                Response response;
                try
                {
                    response = request is PickDestinationRequest pick ? await shell.PickAsync(pick).ConfigureAwait(false) : Handle(request);
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
                {
                    response = new ErrorResponse(e.Message);
                }
                await connection.SendAsync(response with { Id = request.Id }, closed.Token).ConfigureAwait(false);

                if (request is WatchRequest watch)
                    _ = WatchAsync(connection, watch, closed.Token);
                if (request is ShutdownRequest shutdown)
                    requestExit(shutdown.KeepJobsActive);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException) { }
        finally
        {
            closed.Cancel();
        }
    }

    Response Handle(Request request)
    {
        switch (request)
        {
            case StartJobRequest start:
                return manager.Start(start);
            case ListJobsRequest:
                return new JobsResponse(manager.List());
            case GetErrorsRequest errors:
                return new ErrorsResponse(manager.Errors(errors.JobId));
            case PauseRequest pause:
                manager.Pause(pause.JobId, pause.InterruptedOnly);
                return new OkResponse();
            case ResumeRequest resume:
                manager.Resume(resume.JobId, resume.InterruptedOnly);
                return new OkResponse();
            case CancelRequest cancel:
                manager.Cancel(cancel.JobId);
                return new OkResponse();
            case RetryRequest retry:
                manager.Retry(retry.JobId, retry.Conflict, retry.ItemIds);
                return new OkResponse();
            case SkipRequest skip:
                manager.Skip(skip.JobId, skip.ItemIds);
                return new OkResponse();
            case GetJobDetailsRequest details:
                return new JobDetailsResponse(manager.Details(details.JobId));
            case ListItemsRequest items:
                return manager.Items(items);
            case RemoveJobsRequest remove:
                manager.Remove(remove.JobIds);
                return new OkResponse();
            case ReloadSettingsRequest:
                settings.Reload();
                return new OkResponse();
            case ClipboardRequest clip:
                shell.AddToClipboard(clip);
                return new OkResponse();
            case ResolveConflictRequest resolve:
                manager.ResolveConflict(resolve);
                return new OkResponse();
            case PasteRequest paste:
                return shell.Paste(paste);
            case WatchRequest or ShutdownRequest:
                return new OkResponse();
            default:
                return new ErrorResponse($"The agent does not know the request {request.GetType().Name}.");
        }
    }

    async Task WatchAsync(PipeConnection connection, WatchRequest watch, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await connection.SendAsync(new SnapshotEvent(manager.GetSnapshots(watch.JobId)) { Id = watch.Id }, ct).ConfigureAwait(false);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}
