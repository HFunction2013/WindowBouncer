using System.Globalization;
using System.Runtime.InteropServices;
using WindowBouncer.Core;
using WindowBouncer.Win32;

namespace WindowBouncer.UI;

/// <summary>
/// Settings dialog built from raw Win32 controls (STATIC / EDIT / BUTTON / COMBOBOX). Using the
/// native dialog controls keeps the binary trimmable and AOT friendly, unlike WinForms.
/// </summary>
internal sealed class SettingsWindow : NativeWindow
{
    private const string SettingsClassName = "WindowBouncer.Settings";

    private const int IdApply = 100;
    private const int IdDefaults = 101;
    private const int IdRestore = 102;
    private const int IdClose = 103;

    private const int ClientWidthDip = 560;
    private const int ClientHeightDip = 500;

    private readonly BouncerEngine _engine;
    private readonly double _scale;
    private readonly IntPtr _font;
    private readonly int _clientWidth;
    private readonly int _clientHeight;

    private readonly IntPtr _hint;
    private readonly IntPtr _status;
    private readonly IntPtr _editDrag;
    private readonly IntPtr _editRestitution;
    private readonly IntPtr _editFriction;
    private readonly IntPtr _editLaunchThreshold;
    private readonly IntPtr _editStopSpeed;
    private readonly IntPtr _editMaxSpeed;
    private readonly IntPtr _editMaxFlight;
    private readonly IntPtr _comboMode;
    private readonly IntPtr _checkEnabled;

    public SettingsWindow(BouncerEngine engine, IntPtr windowIcon)
    {
        _engine = engine;
        WindowIcon = windowIcon;

        uint dpi = NativeMethods.GetDpiForSystem();
        _scale = dpi / 96.0;

        _clientWidth = Scale(ClientWidthDip);
        _clientHeight = Scale(ClientHeightDip);

        uint style = NativeMethods.WS_OVERLAPPED | NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU;
        NativeMethods.RECT frame = new()
        {
            Left = 0,
            Top = 0,
            Right = _clientWidth,
            Bottom = _clientHeight,
        };
        NativeMethods.AdjustWindowRectEx(ref frame, style, false, 0);

        CreateWindow(
            style,
            0,
            "WindowBouncer - physics settings",
            frame.Right - frame.Left,
            frame.Bottom - frame.Top);

        CenterOnPrimaryScreen();

        _font = NativeMethods.CreateFont(
            FontHeight(10.5),
            0, 0, 0,
            NativeMethods.FW_NORMAL,
            0, 0, 0,
            NativeMethods.DEFAULT_CHARSET,
            0, 0,
            NativeMethods.CLEARTYPE_QUALITY,
            0,
            "Segoe UI");

        int margin = Scale(16);
        _hint = Static(
            "Release a dragged window while the pointer still moves and it keeps gliding. " +
            "Speed decays as exp(-k*t), so k = 2.5 loses about 92 % of the velocity per second.\n" +
            "Screen edges and other windows act as obstacles: the velocity along the collision " +
            "normal is resolved with restitution e, the tangential part is damped by the friction value.\n" +
            "With e = 1 the two-body model conserves mechanical energy; with e < 1 part of it is absorbed.\n" +
            "Only ordinary resizable application windows can be pushed; maximised windows, dialogs and the shell stay solid.",
            margin,
            Scale(14),
            _clientWidth - 2 * margin,
            Scale(108));

        int labelX = margin;
        int controlX = Scale(300);
        int controlWidth = Scale(140);
        int rowY = Scale(132);
        int rowStep = Scale(32);
        int controlHeight = Scale(24);

        _editDrag = EditRow("Air drag k (1/s)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editRestitution = EditRow("Restitution e (0..1)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editFriction = EditRow("Tangential friction (0..1)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editLaunchThreshold = EditRow("Launch speed threshold (px/s)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editStopSpeed = EditRow("Rest speed (px/s)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editMaxSpeed = EditRow("Speed cap (px/s)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);
        _editMaxFlight = EditRow("Max flight time (s)", ref rowY, labelX, controlX, controlWidth, controlHeight, rowStep);

        Static("Window collision model", labelX, rowY + Scale(4), Scale(260), Scale(20));
        _comboMode = NativeMethods.CreateWindowEx(
            0,
            "COMBOBOX",
            string.Empty,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            NativeMethods.WS_VSCROLL | (uint)NativeMethods.CBS_DROPDOWNLIST,
            controlX,
            rowY,
            controlWidth + Scale(20),
            controlHeight * 6,
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(_comboMode, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        NativeMethods.SendMessage(_comboMode, NativeMethods.CB_ADDSTRING, IntPtr.Zero, "Solid obstacle (the hit window does not move)");
        NativeMethods.SendMessage(_comboMode, NativeMethods.CB_ADDSTRING, IntPtr.Zero, "Movable obstacle (two-body impact, mass = area)");
        rowY += rowStep;

        _checkEnabled = NativeMethods.CreateWindowEx(
            0,
            "BUTTON",
            "Effect enabled",
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            (uint)NativeMethods.BS_AUTOCHECKBOX,
            labelX,
            rowY,
            Scale(260),
            Scale(22),
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(_checkEnabled, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        rowY += rowStep;

        _status = Static(string.Empty, labelX, rowY, _clientWidth - 2 * margin, Scale(22));

        int buttonY = _clientHeight - Scale(48);
        Button("Close", IdClose, _clientWidth - Scale(16) - Scale(90), buttonY, Scale(90), Scale(30));
        Button("Restore saved", IdRestore, _clientWidth - Scale(16) - Scale(90) - Scale(8) - Scale(110), buttonY, Scale(110), Scale(30));
        Button("Reset defaults", IdDefaults, _clientWidth - Scale(16) - Scale(90) - Scale(8) - Scale(110) - Scale(8) - Scale(110), buttonY, Scale(110), Scale(30));
        Button("Apply", IdApply, _clientWidth - Scale(16) - Scale(90) - Scale(8) - Scale(110) - Scale(8) - Scale(110) - Scale(8) - Scale(80), buttonY, Scale(80), Scale(30));

        SyncFromEngine();
        NativeMethods.SetTimer(Handle, (UIntPtr)1, 500, IntPtr.Zero);
    }

    protected override string ClassName => SettingsClassName;

    /// <summary>Shows the dialog and pulls the live values in.</summary>
    public void ShowDialog()
    {
        SyncFromEngine();
        NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOW);
        NativeMethods.SetForegroundWindow(Handle);
    }

    public void SyncFromEngine()
    {
        BouncerSettings settings = _engine.Settings;
        SetNumber(_editDrag, settings.AirDragPerSecond, 2);
        SetNumber(_editRestitution, settings.Restitution, 2);
        SetNumber(_editFriction, settings.CollisionFriction, 2);
        SetNumber(_editLaunchThreshold, settings.LaunchSpeedThreshold, 0);
        SetNumber(_editStopSpeed, settings.StopSpeed, 0);
        SetNumber(_editMaxSpeed, settings.MaxSpeed, 0);
        SetNumber(_editMaxFlight, settings.MaxFlightSeconds, 1);

        NativeMethods.SendMessage(_comboMode, NativeMethods.CB_SETCURSEL, (IntPtr)(int)settings.Mode, IntPtr.Zero);
        NativeMethods.SendMessage(
            _checkEnabled,
            NativeMethods.BM_SETCHECK,
            (IntPtr)(settings.Enabled ? NativeMethods.BST_CHECKED : 0),
            IntPtr.Zero);

        UpdateStatus();
    }

    protected override IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_COMMAND:
                switch (NativeMethods.LoWord(wParam))
                {
                    case IdApply:
                        ApplyChanges();
                        return IntPtr.Zero;
                    case IdDefaults:
                        ResetDefaults();
                        return IntPtr.Zero;
                    case IdRestore:
                        RestoreSaved();
                        return IntPtr.Zero;
                    case IdClose:
                        Hide();
                        return IntPtr.Zero;
                }

                break;

            case NativeMethods.WM_CLOSE:
                Hide();
                return IntPtr.Zero;

            case NativeMethods.WM_TIMER:
                if (NativeMethods.IsWindowVisible(Handle))
                {
                    UpdateStatus();
                }

                return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProc(Handle, msg, wParam, lParam);
    }

    private void Hide()
    {
        NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
    }

    private void ApplyChanges()
    {
        BouncerSettings settings = _engine.Settings.Clone();
        settings.AirDragPerSecond = ReadNumber(_editDrag, settings.AirDragPerSecond);
        settings.Restitution = ReadNumber(_editRestitution, settings.Restitution);
        settings.CollisionFriction = ReadNumber(_editFriction, settings.CollisionFriction);
        settings.LaunchSpeedThreshold = ReadNumber(_editLaunchThreshold, settings.LaunchSpeedThreshold);
        settings.StopSpeed = ReadNumber(_editStopSpeed, settings.StopSpeed);
        settings.MaxSpeed = ReadNumber(_editMaxSpeed, settings.MaxSpeed);
        settings.MaxFlightSeconds = ReadNumber(_editMaxFlight, settings.MaxFlightSeconds);
        settings.Mode = SelectedMode(settings.Mode);
        settings.Enabled = IsChecked(_checkEnabled);

        BouncerSettings sanitized = settings.Sanitized();
        _engine.UpdateSettings(sanitized);
        bool saved = SettingsStore.Save(sanitized);
        SyncFromEngine();

        NativeMethods.SetWindowText(
            _status,
            saved
                ? "Saved to " + SettingsStore.FilePath
                : "Applied, but writing the settings file failed.");
    }

    private void ResetDefaults()
    {
        _engine.UpdateSettings(new BouncerSettings());
        SyncFromEngine();
        NativeMethods.SetWindowText(_status, "Defaults restored (press Apply to save).");
    }

    private void RestoreSaved()
    {
        _engine.UpdateSettings(SettingsStore.Load());
        SyncFromEngine();
        NativeMethods.SetWindowText(_status, "Loaded " + SettingsStore.FilePath);
    }

    private void UpdateStatus()
    {
        BouncerSettings settings = _engine.Settings;
        string text = string.Format(
            CultureInfo.InvariantCulture,
            "Kinetic windows: {0}   |   k = {1:0.00} 1/s   |   e = {2:0.00}   |   {3}",
            _engine.ActiveBodies,
            settings.AirDragPerSecond,
            settings.Restitution,
            settings.Enabled ? "enabled" : "disabled");

        NativeMethods.SetWindowText(_status, text);
    }

    private void CenterOnPrimaryScreen()
    {
        NativeMethods.RECT bounds;
        if (!NativeMethods.GetWindowRect(Handle, out bounds))
        {
            return;
        }

        int screenWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        int screenHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        int x = Math.Max(0, (screenWidth - (bounds.Right - bounds.Left)) / 2);
        int y = Math.Max(0, (screenHeight - (bounds.Bottom - bounds.Top)) / 3);

        NativeMethods.SetWindowPos(
            Handle,
            IntPtr.Zero,
            x,
            y,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private CollisionMode SelectedMode(CollisionMode fallback)
    {
        long index = (long)NativeMethods.SendMessage(_comboMode, NativeMethods.CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        return index switch
        {
            0 => CollisionMode.Immovable,
            1 => CollisionMode.TwoBody,
            _ => fallback,
        };
    }

    private static bool IsChecked(IntPtr checkbox) =>
        (long)NativeMethods.SendMessage(checkbox, NativeMethods.BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) ==
        NativeMethods.BST_CHECKED;

    private static void SetNumber(IntPtr edit, double value, int decimals)
    {
        string text = decimals <= 0
            ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        NativeMethods.SetWindowText(edit, text);
    }

    private static double ReadNumber(IntPtr edit, double fallback)
    {
        const int BufferChars = 64;
        IntPtr buffer = Marshal.AllocHGlobal(BufferChars * sizeof(char));
        try
        {
            int length = NativeMethods.GetWindowText(edit, buffer, BufferChars);
            if (length <= 0)
            {
                return fallback;
            }

            string text = (Marshal.PtrToStringUni(buffer, length) ?? string.Empty).Trim();
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : fallback;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private IntPtr EditRow(
        string label,
        ref int rowY,
        int labelX,
        int controlX,
        int controlWidth,
        int controlHeight,
        int rowStep)
    {
        Static(label, labelX, rowY + Scale(4), Scale(270), Scale(20));
        IntPtr edit = NativeMethods.CreateWindowEx(
            NativeMethods.WS_EX_CLIENTEDGE,
            "EDIT",
            string.Empty,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            (uint)NativeMethods.ES_AUTOHSCROLL,
            controlX,
            rowY,
            controlWidth,
            controlHeight,
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(edit, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        rowY += rowStep;
        return edit;
    }

    private IntPtr Static(string text, int x, int y, int width, int height)
    {
        IntPtr control = NativeMethods.CreateWindowEx(
            0,
            "STATIC",
            text,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | (uint)NativeMethods.SS_LEFT,
            x,
            y,
            width,
            height,
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(control, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        return control;
    }

    private void Button(string text, int id, int x, int y, int width, int height)
    {
        IntPtr button = NativeMethods.CreateWindowEx(
            0,
            "BUTTON",
            text,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            (uint)NativeMethods.BS_PUSHBUTTON,
            x,
            y,
            width,
            height,
            Handle,
            (IntPtr)id,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(button, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
    }

    private int Scale(int dip) => (int)Math.Round(dip * _scale);

    private int FontHeight(double points) => -(int)Math.Round(points * 96.0 * _scale / 72.0);
}
