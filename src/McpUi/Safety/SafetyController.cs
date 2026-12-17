using McpUi.Desktop;
using McpUi.Input;
using ModelContextProtocol;

namespace McpUi.Safety;

// Holds the emergency stop state and serializes every action that changes the desktop.
// The stop state is a named event in the session namespace, so every running mcp-ui instance
// (one per stdio client plus an HTTP server) stops and resumes together.
internal sealed class SafetyController : IDisposable
{
    public const string StopEventName = @"Local\McpUi.EmergencyStop";

    private readonly EventWaitHandle stopEvent = new(false, EventResetMode.ManualReset, StopEventName);
    private readonly SemaphoreSlim actionLock = new(1, 1);
    private readonly InputSender input;
    private readonly Thread watcher;
    private volatile CancellationTokenSource stopCts = new();
    private volatile bool disposed;
    private int activeCount;
    private long lastActivityTicks;

    public SafetyController(InputSender input, KeyCombo hotkey)
    {
        this.input = input;
        Hotkey = hotkey;
        watcher = new Thread(WatchStopEvent) { IsBackground = true, Name = "mcp-ui stop watcher" };
        watcher.Start();
    }

    public KeyCombo Hotkey { get; }

    public string HotkeyText => string.Join("+", Hotkey.Text.Split('+').Select(p => p.Length <= 1 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));

    public bool IsStopped => stopEvent.WaitOne(0);

    public bool IsActive => Volatile.Read(ref activeCount) > 0 || (Environment.TickCount64 - Interlocked.Read(ref lastActivityTicks)) < 1000;

    public event Action<bool>? StopChanged;

    public void Stop() => stopEvent.Set();

    public void Resume() => stopEvent.Reset();

    public void Toggle()
    {
        if (IsStopped)
            Resume();
        else
            Stop();
    }

    private void WatchStopEvent()
    {
        while (!disposed)
        {
            try
            {
                if (!stopEvent.WaitOne(500))
                    continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            // Stopped: cancel the running action and let go of everything held down.
            var old = stopCts;
            old.Cancel();
            input.ReleaseAll();
            StopChanged?.Invoke(true);
            while (!disposed && IsStoppedSafe())
                Thread.Sleep(200);
            stopCts = new CancellationTokenSource();
            old.Dispose();
            if (!disposed)
                StopChanged?.Invoke(false);
        }
    }

    private bool IsStoppedSafe()
    {
        try { return stopEvent.WaitOne(0); }
        catch (ObjectDisposedException) { return false; }
    }

    public void ThrowIfStopped()
    {
        if (IsStopped)
            throw new McpException($"Stopped by the user with the emergency stop ({HotkeyText}). Actions that change the desktop are blocked until the user resumes them with the same hotkey or from the mcp-ui tray icon. Do not try to work around this.");
    }

    /// <summary>
    /// Starts an action that changes the desktop: checks the stop state and the secure desktop,
    /// waits for any other action to finish, and returns a scope whose token is cancelled by an emergency stop.
    /// </summary>
    public ActionScope Begin(CancellationToken requestToken)
    {
        ThrowIfStopped();
        string? secure = Elevation.SecureDesktopReason();
        if (secure != null)
            throw new McpException(secure);
        if (!actionLock.Wait(TimeSpan.FromSeconds(60), requestToken))
            throw new McpException("Another action has been running for more than 60 seconds.");
        try
        {
            ThrowIfStopped();
            Interlocked.Increment(ref activeCount);
            var linked = CancellationTokenSource.CreateLinkedTokenSource(requestToken, stopCts.Token);
            return new ActionScope(this, linked);
        }
        catch
        {
            actionLock.Release();
            throw;
        }
    }

    private void End(CancellationTokenSource linked, bool stopped)
    {
        linked.Dispose();
        Interlocked.Exchange(ref lastActivityTicks, Environment.TickCount64);
        Interlocked.Decrement(ref activeCount);
        if (stopped)
            input.ReleaseAll();
        actionLock.Release();
    }

    public void Dispose()
    {
        disposed = true;
        stopEvent.Dispose();
    }

    internal sealed class ActionScope : IDisposable
    {
        private readonly SafetyController owner;
        private readonly CancellationTokenSource linked;
        private bool done;

        public ActionScope(SafetyController owner, CancellationTokenSource linked)
        {
            this.owner = owner;
            this.linked = linked;
        }

        public CancellationToken Token => linked.Token;

        /// <summary>Throws when the user pressed the emergency stop while the action runs.</summary>
        public void Checkpoint()
        {
            if (owner.IsStopped)
                throw new McpException($"Stopped by the user with the emergency stop ({owner.HotkeyText}) while the action was running.");
            linked.Token.ThrowIfCancellationRequested();
        }

        public void Dispose()
        {
            if (done)
                return;
            done = true;
            owner.End(linked, owner.IsStopped);
        }
    }
}
