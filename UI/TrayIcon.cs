using WindowBouncer.Win32;

namespace WindowBouncer.UI;

/// <summary>
/// Notification-area icon plus its context menu. The icon is taken from the executable itself
/// (the .ico embedded by the build), so no extra resource file has to be shipped next to the exe.
/// </summary>
internal sealed class TrayIcon : NativeWindow
{
    private const string TrayClassName = "WindowBouncer.Tray";
    private const uint TrayMessage = NativeMethods.WM_APP + 1;
    private const int MenuIdEnabled = 1;
    private const int MenuIdSettings = 2;
    private const int MenuIdExit = 3;

    private readonly Func<bool> _isEnabled;
    private readonly Action _onToggleEnabled;
    private readonly Action _onOpenSettings;
    private readonly Action _onExit;
    private readonly IntPtr _icon;
    private bool _added;

    public TrayIcon(IntPtr icon, Func<bool> isEnabled, Action onToggleEnabled, Action onOpenSettings, Action onExit)
    {
        _icon = icon;
        _isEnabled = isEnabled;
        _onToggleEnabled = onToggleEnabled;
        _onOpenSettings = onOpenSettings;
        _onExit = onExit;

        WindowIcon = icon;
        CreateWindow(NativeMethods.WS_POPUP, 0, "WindowBouncer", 0, 0);

        if (Handle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.NOTIFYICONDATAW data = new()
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = Handle,
            uID = 1,
            uFlags = (int)(NativeMethods.NIF_ICON | NativeMethods.NIF_MESSAGE | NativeMethods.NIF_TIP),
            uCallbackMessage = (int)TrayMessage,
            hIcon = icon,
            szTip = "WindowBouncer - release a window and it keeps gliding",
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
    }

    protected override string ClassName => TrayClassName;

    protected override IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == TrayMessage)
        {
            int mouseMessage = NativeMethods.LoWord(lParam);
            switch ((uint)mouseMessage)
            {
                case NativeMethods.WM_LBUTTONDBLCLK:
                    _onOpenSettings();
                    return IntPtr.Zero;
                case NativeMethods.WM_RBUTTONUP:
                case NativeMethods.WM_CONTEXTMENU:
                    ShowMenu();
                    return IntPtr.Zero;
            }

            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_COMMAND)
        {
            switch (NativeMethods.LoWord(wParam))
            {
                case MenuIdEnabled:
                    _onToggleEnabled();
                    return IntPtr.Zero;
                case MenuIdSettings:
                    _onOpenSettings();
                    return IntPtr.Zero;
                case MenuIdExit:
                    _onExit();
                    return IntPtr.Zero;
            }
        }

        if (msg == NativeMethods.WM_DESTROY)
        {
            NativeMethods.PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProc(Handle, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        IntPtr menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            uint enabledFlags = NativeMethods.MF_STRING | (_isEnabled() ? NativeMethods.MF_CHECKED : 0);
            NativeMethods.AppendMenu(menu, enabledFlags, (UIntPtr)MenuIdEnabled, "Enabled");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, (UIntPtr)MenuIdSettings, "Physics settings...");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, (UIntPtr)MenuIdExit, "Exit");

            NativeMethods.POINT cursor;
            NativeMethods.GetCursorPos(out cursor);

            // Required so the popup closes when the user clicks elsewhere.
            NativeMethods.SetForegroundWindow(Handle);
            NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_RIGHTBUTTON,
                cursor.X,
                cursor.Y,
                Handle,
                IntPtr.Zero);
            NativeMethods.PostMessage(Handle, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    public void Remove()
    {
        if (!_added)
        {
            return;
        }

        NativeMethods.NOTIFYICONDATAW data = new()
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = Handle,
            uID = 1,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
        _added = false;
    }

    public override string ToString() => _added ? "tray icon registered" : "tray icon NOT registered";
}
