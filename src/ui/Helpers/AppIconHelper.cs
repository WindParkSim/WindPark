using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindPark.UI.Helpers;

/// <summary>
/// Loads WindPark.ico preserving all embedded native resolutions (16..256px) and stamps native Win32
/// class/window icons plus Shell AppUserModel relaunch properties so Windows 11 titlebars, Alt-Tab
/// switchers, and taskbar buttons always display WindPark's icon regardless of launch shortcut.
/// </summary>
public static class AppIconHelper
{
    public const string UiPackUriString = "pack://application:,,,/WindPark.UI;component/Assets/WindPark.ico";
    public const string AppUserModelId = "WindParkSim.WindPark";
    public const string RelaunchDisplayName = "WindPark";
    public const int MainIconResourceId = 32512;

    private const string AppFallbackUriString = "pack://application:,,,/Assets/WindPark.ico";

    private const uint ImageIcon = 1;
    private const uint LrShared = 0x8000;
    private const int SmCxIcon = 11;
    private const int SmCyIcon = 12;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    internal const int GclpHIcon = -14;
    internal const int GclpHIconSm = -34;
    private const int WmDestroy = 0x0002;
    private const int WmSetIcon = 0x0080;
    private const int IconSmall = 0;
    private const int IconBig = 1;
    private const ushort VtEmpty = 0;
    private const ushort VtLpWStr = 31;

    private static readonly Guid IidIPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid FmtIdAppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    private static readonly PropertyKey PkeyRelaunchCommand = new(FmtIdAppUserModel, 2);
    private static readonly PropertyKey PkeyRelaunchIconResource = new(FmtIdAppUserModel, 3);
    private static readonly PropertyKey PkeyRelaunchDisplayNameResource = new(FmtIdAppUserModel, 4);
    private static readonly PropertyKey PkeyAppUserModelId = new(FmtIdAppUserModel, 5);

    private static readonly DependencyProperty IsNativeIconAttachedProperty =
        DependencyProperty.RegisterAttached(
            "IsNativeIconAttached",
            typeof(bool),
            typeof(AppIconHelper),
            new PropertyMetadata(false));

    private static readonly object SyncRoot = new();
    private static ImageSource? _sharedIcon;
    private static bool _classHandlerRegistered;

    public static ImageSource? SharedIcon
    {
        get
        {
            if (_sharedIcon is not null)
            {
                return _sharedIcon;
            }

            lock (SyncRoot)
            {
                if (_sharedIcon is not null)
                {
                    return _sharedIcon;
                }

                _sharedIcon = TryLoadMultiResIcon(UiPackUriString)
                    ?? TryLoadMultiResIcon(AppFallbackUriString);
                return _sharedIcon;
            }
        }
    }

    public static void TrySetProcessAppUserModelId()
    {
        try
        {
            int hr = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            if (hr != 0)
            {
                Trace.TraceWarning($"AppIconHelper: SetCurrentProcessExplicitAppUserModelID returned 0x{hr:X8}");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to set AppUserModelID: {ex.Message}");
        }
    }

    public static void ApplyToWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Icon is null && SharedIcon is { } icon)
        {
            window.Icon = icon;
        }
    }

    /// <summary>
    /// Attaches an idempotent SourceInitialized hook (or applies immediately when the HWND already exists)
    /// that binds Win32 class/window icons and Windows 11 taskbar relaunch properties before Show completes.
    /// </summary>
    public static void AttachNativeWindowIcon(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if ((bool)window.GetValue(IsNativeIconAttachedProperty))
        {
            return;
        }

        window.SetValue(IsNativeIconAttachedProperty, true);

        IntPtr existingHwnd = new WindowInteropHelper(window).Handle;
        if (existingHwnd != IntPtr.Zero)
        {
            ApplyNativeWindowIcon(window, existingHwnd);
            return;
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            ApplyNativeWindowIcon(window, hwnd);
        }

        window.SourceInitialized += OnSourceInitialized;
    }

    public static void RegisterGlobalWindowIcon()
    {
        lock (SyncRoot)
        {
            if (_classHandlerRegistered)
            {
                return;
            }

            if (SharedIcon is { } icon)
            {
                try
                {
                    // Set default Window.Icon metadata so every WPF Window carries the 7-frame ICO
                    // BEFORE Win32 CreateWindowEx / HSHELL_WINDOWCREATED fires (prevents blank taskbar icons).
                    Window.IconProperty.OverrideMetadata(
                        typeof(Window),
                        new FrameworkPropertyMetadata(icon));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    // Fallback for test hosts that already registered metadata or instantiated a Window.
                    Trace.TraceWarning($"AppIconHelper: OverrideMetadata unavailable, using Loaded fallback: {ex.Message}");
                }
            }

            // Always register the Loaded class handler as well so windows that did not explicitly call
            // AttachNativeWindowIcon still receive native class/window icons and Shell properties.
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Window win)
                    {
                        ApplyToWindow(win);
                        AttachNativeWindowIcon(win);
                    }
                }));
            _classHandlerRegistered = true;
        }
    }

    internal static bool TryLoadProcessModuleIcons(out IntPtr hIconBig, out IntPtr hIconSmall)
    {
        IntPtr hModule = GetModuleHandleW(null);
        return TryLoadModuleIcons(hModule, out hIconBig, out hIconSmall);
    }

    internal static bool TryLoadModuleIcons(IntPtr hModule, out IntPtr hIconBig, out IntPtr hIconSmall)
    {
        hIconBig = IntPtr.Zero;
        hIconSmall = IntPtr.Zero;
        if (hModule == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            int bigWidth = GetSystemMetrics(SmCxIcon);
            int bigHeight = GetSystemMetrics(SmCyIcon);
            int smallWidth = GetSystemMetrics(SmCxSmIcon);
            int smallHeight = GetSystemMetrics(SmCySmIcon);

            // LR_SHARED handles are owned by the OS for the process lifetime and must not be passed to DestroyIcon.
            hIconBig = LoadImageW(hModule, (IntPtr)MainIconResourceId, ImageIcon, bigWidth, bigHeight, LrShared);
            hIconSmall = LoadImageW(hModule, (IntPtr)MainIconResourceId, ImageIcon, smallWidth, smallHeight, LrShared);
            return hIconBig != IntPtr.Zero || hIconSmall != IntPtr.Zero;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to load Win32 module icons: {ex.Message}");
            hIconBig = IntPtr.Zero;
            hIconSmall = IntPtr.Zero;
            return false;
        }
    }

    internal static void ApplyNativeIconsToHwnd(IntPtr hwnd, IntPtr hIconBig, IntPtr hIconSmall)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (hIconBig != IntPtr.Zero)
        {
            _ = SetClassLongPtr(hwnd, GclpHIcon, hIconBig);
            _ = SendMessageW(hwnd, WmSetIcon, (IntPtr)IconBig, hIconBig);
        }

        if (hIconSmall != IntPtr.Zero)
        {
            _ = SetClassLongPtr(hwnd, GclpHIconSm, hIconSmall);
            _ = SendMessageW(hwnd, WmSetIcon, (IntPtr)IconSmall, hIconSmall);
        }
    }

    internal static bool TryApplyShellTaskbarProperties(IntPtr hwnd, string executablePath)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        IPropertyStore? store = null;
        try
        {
            Guid iid = IidIPropertyStore;
            int hr = SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            if (hr != 0 || store is null)
            {
                Trace.TraceWarning($"AppIconHelper: SHGetPropertyStoreForWindow failed (0x{hr:X8}).");
                return false;
            }

            string iconResource = $"{executablePath},-{MainIconResourceId}";
            string relaunchCommand = $"\"{executablePath}\"";

            if (!SetStringProperty(store, PkeyAppUserModelId, AppUserModelId)
                || !SetStringProperty(store, PkeyRelaunchIconResource, iconResource)
                || !SetStringProperty(store, PkeyRelaunchCommand, relaunchCommand)
                || !SetStringProperty(store, PkeyRelaunchDisplayNameResource, RelaunchDisplayName))
            {
                return false;
            }

            int commitHr = store.Commit();
            if (commitHr != 0)
            {
                Trace.TraceWarning($"AppIconHelper: IPropertyStore.Commit failed (0x{commitHr:X8}).");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to apply Shell taskbar properties: {ex.Message}");
            return false;
        }
        finally
        {
            if (store is not null)
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }
    }

    internal static bool TryClearShellTaskbarProperties(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        IPropertyStore? store = null;
        try
        {
            Guid iid = IidIPropertyStore;
            int hr = SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            if (hr != 0 || store is null)
            {
                return false;
            }

            var empty = PropVariant.Empty;
            var pkeyId = PkeyAppUserModelId;
            var pkeyIcon = PkeyRelaunchIconResource;
            var pkeyCmd = PkeyRelaunchCommand;
            var pkeyName = PkeyRelaunchDisplayNameResource;

            _ = store.SetValue(ref pkeyId, ref empty);
            _ = store.SetValue(ref pkeyIcon, ref empty);
            _ = store.SetValue(ref pkeyCmd, ref empty);
            _ = store.SetValue(ref pkeyName, ref empty);
            return store.Commit() == 0;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to clear Shell taskbar properties: {ex.Message}");
            return false;
        }
        finally
        {
            if (store is not null)
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }
    }

    internal static string? TryReadShellPropertyString(IntPtr hwnd, uint pid)
    {
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        IPropertyStore? store = null;
        PropVariant value = PropVariant.Empty;
        try
        {
            Guid iid = IidIPropertyStore;
            int hr = SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            if (hr != 0 || store is null)
            {
                return null;
            }

            var key = new PropertyKey(FmtIdAppUserModel, pid);
            if (store.GetValue(ref key, out value) != 0)
            {
                return null;
            }

            return value.vt == VtLpWStr && value.ptr1 != IntPtr.Zero
                ? Marshal.PtrToStringUni(value.ptr1)
                : null;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to read Shell property pid={pid}: {ex.Message}");
            return null;
        }
        finally
        {
            value.Dispose();
            if (store is not null)
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }
    }

    internal static IntPtr GetClassLongPtr(IntPtr hwnd, int nIndex) =>
        IntPtr.Size == 8 ? GetClassLongPtr64(hwnd, nIndex) : new IntPtr(GetClassLong32(hwnd, nIndex));

    private static void ApplyNativeWindowIcon(Window window, IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        bool hasModuleIcons = TryLoadProcessModuleIcons(out IntPtr hIconBig, out IntPtr hIconSmall);
        if (hasModuleIcons)
        {
            ApplyNativeIconsToHwnd(hwnd, hIconBig, hIconSmall);
        }

        string? executablePath = Environment.ProcessPath;
        if (window.ShowInTaskbar
            && hasModuleIcons
            && !string.IsNullOrWhiteSpace(executablePath)
            && TryApplyShellTaskbarProperties(hwnd, executablePath))
        {
            HwndSource? source = HwndSource.FromHwnd(hwnd);
            if (source is not null)
            {
                HwndSourceHook? hook = null;
                hook = (IntPtr msgHwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == WmDestroy)
                    {
                        _ = TryClearShellTaskbarProperties(msgHwnd);
                        if (hook is not null)
                        {
                            source.RemoveHook(hook);
                        }
                    }

                    return IntPtr.Zero;
                };
                source.AddHook(hook);
            }
        }
    }

    private static bool SetStringProperty(IPropertyStore store, PropertyKey key, string value)
    {
        PropVariant pv = PropVariant.FromString(value);
        try
        {
            int hr = store.SetValue(ref key, ref pv);
            if (hr != 0)
            {
                Trace.TraceWarning($"AppIconHelper: IPropertyStore.SetValue(pid={key.pid}) failed (0x{hr:X8}).");
                return false;
            }

            return true;
        }
        finally
        {
            pv.Dispose();
        }
    }

    private static IntPtr SetClassLongPtr(IntPtr hwnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetClassLongPtr64(hwnd, nIndex, dwNewLong) : new IntPtr(SetClassLong32(hwnd, nIndex, dwNewLong.ToInt32()));

    private static ImageSource? TryLoadMultiResIcon(string uriString)
    {
        try
        {
            var uri = new Uri(uriString, UriKind.Absolute);
            // BitmapFrame.Create preserves the entire IconBitmapDecoder (all 7 frames: 16..256px),
            // letting WPF pick native 16/24px for ICON_SMALL and 32/48px for ICON_BIG.
            var frame = BitmapFrame.Create(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to load icon from '{uriString}': {ex.Message}");
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid fmtid, uint pid)
    {
        public readonly Guid fmtid = fmtid;
        public readonly uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant : IDisposable
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr ptr1;
        public IntPtr ptr2;

        public static PropVariant Empty => default;

        public static PropVariant FromString(string value) => new()
        {
            vt = VtLpWStr,
            ptr1 = Marshal.StringToCoTaskMemUni(value)
        };

        public void Dispose()
        {
            if (vt != VtEmpty || ptr1 != IntPtr.Zero || ptr2 != IntPtr.Zero)
            {
                _ = PropVariantClear(ref this);
            }
        }
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PropertyKey pkey);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant pv);

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant pv);

        [PreserveSig]
        int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetClassLongW", SetLastError = true)]
    private static extern int SetClassLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetClassLongW", SetLastError = true)]
    private static extern int GetClassLong32(IntPtr hWnd, int nIndex);
}
