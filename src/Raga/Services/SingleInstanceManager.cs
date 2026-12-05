using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Raga.Services;

public sealed class SingleInstanceManager : IDisposable
{
    public const string MutexName = @"Global\RagaWindowsMusicPlayerMutex";
    private const string ActivateEventName = @"Global\RagaWindowsMusicPlayerActivateEvent";
    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;
    private const int ASFW_ANY = -1;

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _registeredWait;
    private Action? _onSecondInstanceActivated;
    private bool _disposed;

    public bool IsPrimaryInstance { get; private set; }

    public bool TryAcquireOrActivateExisting(Action? onSecondInstanceActivated = null)
    {
        _onSecondInstanceActivated = onSecondInstanceActivated;

        try
        {
            _mutex = new Mutex(initiallyOwned: false, name: MutexName);
            try
            {
                _ownsMutex = _mutex.WaitOne(0, exitContext: false);
            }
            catch (AbandonedMutexException)
            {
                // Previous instance terminated unexpectedly; we now own the mutex.
                _ownsMutex = true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            _ownsMutex = false;
        }

        if (!_ownsMutex)
        {
            IsPrimaryInstance = false;
            SignalExistingInstance();
            _mutex?.Dispose();
            _mutex = null;
            return false;
        }

        IsPrimaryInstance = true;
        RegisterActivationListener();
        return true;
    }

    public static void BringWindowToForeground(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return;
        }

        if (IsIconic(windowHandle))
        {
            ShowWindow(windowHandle, SW_RESTORE);
        }
        else
        {
            ShowWindow(windowHandle, SW_SHOW);
        }

        SetForegroundWindow(windowHandle);
    }

    private void RegisterActivationListener()
    {
        try
        {
            _activateEvent = new EventWaitHandle(
                initialState: false,
                mode: EventResetMode.AutoReset,
                name: ActivateEventName);

            _registeredWait = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                static (state, _) =>
                {
                    if (state is SingleInstanceManager manager)
                    {
                        manager._onSecondInstanceActivated?.Invoke();
                    }
                },
                this,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
            // Continue running even if activation event registration fails.
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            AllowSetForegroundWindow(ASFW_ANY);

            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? existingEvent))
            {
                using (existingEvent)
                {
                    existingEvent.Set();
                }
            }
        }
        catch
        {
            // Fall through to direct window handle activation.
        }

        try
        {
            using var current = Process.GetCurrentProcess();
            foreach (Process process in Process.GetProcessesByName(current.ProcessName))
            {
                using (process)
                {
                    if (process.Id == current.Id)
                    {
                        continue;
                    }

                    IntPtr handle = process.MainWindowHandle;
                    if (handle != IntPtr.Zero)
                    {
                        BringWindowToForeground(handle);
                        break;
                    }
                }
            }
        }
        catch
        {
            // Best-effort foreground activation.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_registeredWait is not null)
        {
            _registeredWait.Unregister(null);
            _registeredWait = null;
        }

        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Ignore if Dispose is invoked from a non-owning thread.
                }
                _ownsMutex = false;
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}
