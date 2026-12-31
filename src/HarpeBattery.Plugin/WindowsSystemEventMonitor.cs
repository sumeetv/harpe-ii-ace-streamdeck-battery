using System.Runtime.InteropServices;

namespace HarpeBattery.Plugin;

/// <summary>
/// Runs a tiny hidden top-level Win32 window on a dedicated background thread to receive
/// Windows broadcast messages for system sleep/resume (WM_POWERBROADCAST) and USB plug/unplug (WM_DEVICECHANGE).
/// Note: Must be a hidden top-level window (not HWND_MESSAGE) because Windows only delivers
/// broadcast power and device notifications to top-level windows.
/// </summary>
internal sealed class WindowsSystemEventMonitor : IDisposable
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmDeviceChange = 0x0219;

    private const int PbtApmSuspend = 0x0004;
    private const int PbtApmResumeSuspend = 0x0007;
    private const int PbtApmResumeAutomatic = 0x0012;

    private const int DbtDevNodesChanged = 0x0007;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;

    private readonly Action _onSuspend;
    private readonly Action _onResume;
    private readonly Action _onUsbChanged;
    private readonly Action<string> _log;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _readyEvent = new(false);
    private readonly WndProcDelegate _wndProc; // Field-rooted so GC never collects native callback delegate
    private readonly object _debounceLock = new();

    private IntPtr _hwnd;
    private Timer? _usbDebounceTimer;
    private bool _disposed;

    public WindowsSystemEventMonitor(
        Action onSuspend,
        Action onResume,
        Action onUsbChanged,
        Action<string> log)
    {
        _onSuspend = onSuspend;
        _onResume = onResume;
        _onUsbChanged = onUsbChanged;
        _log = log;
        _wndProc = WindowProc;

        _thread = new Thread(MessageLoopThread)
        {
            IsBackground = true,
            Name = "HarpeBattery.Win32EventLoop"
        };
        _thread.Start();
        _readyEvent.Wait(TimeSpan.FromSeconds(5));
    }

    private void MessageLoopThread()
    {
        string className = $"HarpeBatteryEventWindow_{Guid.NewGuid():N}";
        IntPtr hInstance = GetModuleHandleW(null);

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = className
        };

        ushort atom = RegisterClassExW(ref wc);
        if (atom == 0)
        {
            _log($"RegisterClassExW failed (Win32 error {Marshal.GetLastWin32Error()}).");
            _readyEvent.Set();
            return;
        }

        _hwnd = CreateWindowExW(
            0,
            className,
            "HarpeBatteryEventWindow",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        _readyEvent.Set();

        if (_hwnd == IntPtr.Zero)
        {
            _log($"CreateWindowExW failed (Win32 error {Marshal.GetLastWin32Error()}).");
            UnregisterClassW(className, hInstance);
            return;
        }

        _log("Windows power & USB event listener started.");

        while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        _hwnd = IntPtr.Zero;
        UnregisterClassW(className, hInstance);
        _log("Windows power & USB event listener stopped.");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmPowerBroadcast:
            {
                int powerEvent = unchecked((int)wParam.ToInt64());
                if (powerEvent == PbtApmSuspend)
                {
                    _log("WM_POWERBROADCAST: PBT_APMSUSPEND");
                    _onSuspend();
                }
                else if (powerEvent is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                {
                    _log($"WM_POWERBROADCAST: Resume (0x{powerEvent:X4})");
                    _onResume();
                }

                return new IntPtr(1);
            }

            case WmDeviceChange:
            {
                int devEvent = unchecked((int)wParam.ToInt64());
                if (devEvent is DbtDeviceArrival or DbtDeviceRemoveComplete or DbtDevNodesChanged)
                {
                    ScheduleDebouncedUsbRefresh();
                }

                return new IntPtr(1);
            }

            case WmClose:
                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ScheduleDebouncedUsbRefresh()
    {
        lock (_debounceLock)
        {
            if (_disposed)
            {
                return;
            }

            _usbDebounceTimer ??= new Timer(_ => _onUsbChanged(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _usbDebounceTimer.Change(TimeSpan.FromMilliseconds(1500), Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_debounceLock)
        {
            _usbDebounceTimer?.Dispose();
            _usbDebounceTimer = null;
        }

        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        _thread.Join(TimeSpan.FromSeconds(2));
        _readyEvent.Dispose();
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);
}
