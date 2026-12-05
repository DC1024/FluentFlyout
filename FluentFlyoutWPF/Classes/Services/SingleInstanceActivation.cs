namespace FluentFlyoutWPF.Classes.Services;

// Construct and dispose on the owning UI thread. The event must exist before election:
// a second launch can signal it even before the primary starts listening.
internal sealed class SingleInstanceActivation : IDisposable
{
    private readonly EventWaitHandle openSettings;
    private readonly Mutex mutex;
    private RegisteredWaitHandle? listener;
    public bool IsPrimary { get; }

    public SingleInstanceActivation(string name)
    {
        openSettings = new EventWaitHandle(false, EventResetMode.AutoReset, name + "_OpenSettings");
        mutex = new Mutex(false, name);
        try { IsPrimary = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }

    public void SignalExistingInstance(bool minimized)
    {
        if (!minimized) openSettings.Set();
    }

    public void Listen(Action activate)
    {
        listener = ThreadPool.RegisterWaitForSingleObject(openSettings, (_, _) => activate(), null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose();
        openSettings.Dispose();
    }
}
