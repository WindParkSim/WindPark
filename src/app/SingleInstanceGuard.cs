using System.Runtime.InteropServices;
using System.Text;

namespace WindPark.App;

/// <summary>
/// OS-level single-instance guard using a per-user named Mutex (BL-054).
/// Prevents accidental duplicate WindPark launches and brings an existing control room window to the foreground.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultMutexName = @"Local\WindPark.App.SingleInstance";

    private readonly Mutex _mutex;
    private bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceGuard(string mutexName = DefaultMutexName)
    {
        _mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
        _ownsMutex = createdNew;
    }

    public bool IsPrimaryInstance => _ownsMutex;

    /// <summary>
    /// Attempts to locate and bring an already-running WindPark main window to the foreground.
    /// Returns true if a matching window handle was found and activated.
    /// </summary>
    public static bool TryBringExistingWindowToFront()
    {
        try
        {
            IntPtr found = IntPtr.Zero;
            int currentPid = Environment.ProcessId;

            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd))
                {
                    return true;
                }

                _ = GetWindowThreadProcessId(hWnd, out uint windowPid);
                if (windowPid == (uint)currentPid)
                {
                    return true;
                }

                int length = GetWindowTextLength(hWnd);
                if (length <= 0)
                {
                    return true;
                }

                var sb = new StringBuilder(length + 1);
                _ = GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (title.StartsWith("WindPark", StringComparison.OrdinalIgnoreCase))
                {
                    found = hWnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            if (found == IntPtr.Zero)
            {
                return false;
            }

            if (IsIconic(found))
            {
                _ = ShowWindow(found, SwRestore);
            }

            _ = SetForegroundWindow(found);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if released from a different thread during abnormal shutdown.
            }
            _ownsMutex = false;
        }

        _mutex.Dispose();
    }

    private const int SwRestore = 9;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
