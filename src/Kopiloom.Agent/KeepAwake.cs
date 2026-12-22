using System.Runtime.InteropServices;

namespace Kopiloom.Agent;

/// <summary>Keeps Windows from sleeping while any job runs.</summary>
/// <remarks><c>SetThreadExecutionState</c> holds for the thread that calls it, so one dedicated thread owns it.</remarks>
sealed partial class KeepAwake : IDisposable
{
    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    readonly AutoResetEvent changed = new(false);
    readonly Thread thread;
    volatile bool awake, stopping;

    public KeepAwake()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Kopiloom keep awake" };
        thread.Start();
    }

    public void Set(bool keepAwake)
    {
        if (awake == keepAwake) return;
        awake = keepAwake;
        changed.Set();
    }

    void Run()
    {
        while (true)
        {
            changed.WaitOne();
            if (stopping) break;
            SetThreadExecutionState(awake ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
        }
        SetThreadExecutionState(ES_CONTINUOUS);
    }

    public void Dispose()
    {
        stopping = true;
        changed.Set();
        thread.Join();
        changed.Dispose();
    }
}
