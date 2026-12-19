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
    private const int IdFun = 104;

    private const int ClientWidthDip = 560;

    private static readonly string[] FieldLabels =
    {
        "Air drag k (1/s)",
        "Restitution e (0..1)",
        "Tangential friction (0..1)",
        "Gravity g (px/s^2)",
        "Gravity direction (deg)",
        "Launch speed threshold (px/s)",
        "Rest speed (px/s)",
        "Speed cap (px/s)",
        "Max flight time (s)",
    };

    private static readonly string[] ModeLabels =
    {
        "Movable obstacle (two-body, mass = area)",
        "Solid obstacle (immovable)",
    };

    private const string PortalLabel = "ScreenPortal (wrap around desktop edges)";

    private static string HintText =>
        "Release a dragged window while the pointer still moves and it keeps gliding. " +
        "Speed decays as exp(-k*t) with air drag k; gravity g pulls along the direction angle " +
        "(0 = right, 90 = up, 180 = left, 270 = down).\n" +
        "Screen edges and other windows reflect the window: the normal velocity uses restitution e " +
        "(e = 1 conserves mechanical energy in a two-body impact), the tangential part uses friction. " +
        "Only ordinary resizable application windows are pushed; maximised windows, dialogs and the shell stay solid.\n" +
        "ScreenPortal wraps a window that leaves one desktop edge back in from the opposite edge.\n" +
        "Numeric fields accept inf: k = inf stops at once, e/friction = inf act as 1, caps = inf are unlimited.\n" +
        "Settings file: " + SettingsStore.FilePath +
        (SettingsStore.IsPortable ? " (portable, next to the executable)" : string.Empty);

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
    private readonly IntPtr _editGravity;
    private readonly IntPtr _editGravityDirection;
    private readonly IntPtr _editLaunchThreshold;
    private readonly IntPtr _editStopSpeed;
    private readonly IntPtr _editMaxSpeed;
    private readonly IntPtr _editMaxFlight;
    private readonly IntPtr _comboMode;
    private readonly IntPtr _checkEnabled;
    private readonly IntPtr _checkPortal;

    public SettingsWindow(BouncerEngine engine, IntPtr windowIcon)
    {
        _engine = engine;
        WindowIcon = windowIcon;

        uint dpi = NativeMethods.GetDpiForSystem();
        _scale = dpi / 96.0;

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
        int hintTop = Scale(14);
        string hintText = HintText;

        // Every text is measured with the real font, so nothing can be clipped, whatever the DPI
        // scale is: the label column, the combo box and the dialog width all follow the text.
        int widestLabel = 0;
        foreach (string label in FieldLabels)
        {
            widestLabel = Math.Max(widestLabel, MeasureLineWidth(label, _font));
        }

        int widestMode = 0;
        foreach (string mode in ModeLabels)
        {
            widestMode = Math.Max(widestMode, MeasureLineWidth(mode, _font));
        }

        int labelX = margin;
        int controlX = Math.Max(Scale(300), labelX + widestLabel + Scale(16));
        int labelWidth = controlX - labelX - Scale(8);
        int controlWidth = Scale(140);
        // Room for the drop-down arrow and a little padding around the longest entry.
        int comboWidth = Math.Min(widestMode + Scale(44), Scale(520));
        int portalWidth = MeasureLineWidth(PortalLabel, _font) + Scale(28);
        int clientWidth = Math.Max(
            Scale(ClientWidthDip),
            Math.Max(controlX + Math.Max(comboWidth, controlWidth) + margin, labelX + portalWidth + margin));
        int hintWidth = clientWidth - 2 * margin;

        // The dialog height follows from the measured hint height.
        int hintHeight = MeasureTextHeight(hintText, _font, hintWidth);

        int controlHeight = Scale(24);
        int rowStep = Scale(32);
        int rowsTop = hintTop + hintHeight + Scale(12);
        // 9 edit rows + collision model combo + 2 checkboxes (Effect enabled, ScreenPortal).
        int statusTop = rowsTop + rowStep * 12;
        int buttonTop = statusTop + Scale(26) + Scale(12);
        int clientHeight = buttonTop + Scale(30) + margin;

        _clientWidth = clientWidth;
        _clientHeight = clientHeight;

        uint style = NativeMethods.WS_OVERLAPPED | NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU;
        NativeMethods.RECT frame = new()
        {
            Left = 0,
            Top = 0,
            Right = clientWidth,
            Bottom = clientHeight,
        };
        NativeMethods.AdjustWindowRectEx(ref frame, style, false, 0);

        CreateWindow(
            style,
            0,
            SettingsStore.IsPortable ? "WindowBouncer - physics settings (portable)" : "WindowBouncer - physics settings",
            frame.Right - frame.Left,
            frame.Bottom - frame.Top);

        CenterOnPrimaryScreen();

        _hint = Static(hintText, margin, hintTop, hintWidth, hintHeight);

        int rowY = rowsTop;
        _editDrag = EditRow(FieldLabels[0], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editRestitution = EditRow(FieldLabels[1], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editFriction = EditRow(FieldLabels[2], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editGravity = EditRow(FieldLabels[3], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editGravityDirection = EditRow(FieldLabels[4], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editLaunchThreshold = EditRow(FieldLabels[5], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editStopSpeed = EditRow(FieldLabels[6], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editMaxSpeed = EditRow(FieldLabels[7], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editMaxFlight = EditRow(FieldLabels[8], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);

        Static("Window collision model", labelX, rowY + Scale(4), labelWidth, Scale(20));
        _comboMode = NativeMethods.CreateWindowEx(
            0,
            "COMBOBOX",
            string.Empty,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            NativeMethods.WS_VSCROLL | (uint)NativeMethods.CBS_DROPDOWNLIST,
            controlX,
            rowY,
            comboWidth,
            controlHeight * 6,
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(_comboMode, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        foreach (string mode in ModeLabels)
        {
            NativeMethods.SendMessage(_comboMode, NativeMethods.CB_ADDSTRING, IntPtr.Zero, mode);
        }

        // A drop-down list is never wider than the closed box unless told so explicitly.
        NativeMethods.SendMessage(_comboMode, NativeMethods.CB_SETDROPPEDWIDTH, (IntPtr)comboWidth, IntPtr.Zero);
        rowY += rowStep;

        _checkEnabled = Checkbox("Effect enabled", labelX, rowY, labelWidth);
        rowY += rowStep;

        _checkPortal = Checkbox(PortalLabel, labelX, rowY, Math.Max(labelWidth, portalWidth));
        rowY += rowStep;

        _status = Static(string.Empty, labelX, statusTop, _clientWidth - 2 * margin, Scale(22));

        int buttonY = buttonTop;
        int buttonRight = _clientWidth - Scale(16);
        const int Gap = 8;
        int closeX = buttonRight - Scale(90);
        int restoreX = closeX - Scale(Gap) - Scale(110);
        int defaultsX = restoreX - Scale(Gap) - Scale(110);
        int applyX = defaultsX - Scale(Gap) - Scale(80);
        int funX = applyX - Scale(Gap) - Scale(64);
        Button("Close", IdClose, closeX, buttonY, Scale(90), Scale(30));
        Button("Restore saved", IdRestore, restoreX, buttonY, Scale(110), Scale(30));
        Button("Reset defaults", IdDefaults, defaultsX, buttonY, Scale(110), Scale(30));
        Button("Apply", IdApply, applyX, buttonY, Scale(80), Scale(30));
        Button("Fun", IdFun, funX, buttonY, Scale(64), Scale(30));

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
        SetNumber(_editDrag, settings.AirDragPerSecond);
        SetNumber(_editRestitution, settings.Restitution);
        SetNumber(_editFriction, settings.CollisionFriction);
        SetNumber(_editGravity, settings.Gravity);
        SetNumber(_editGravityDirection, settings.GravityDirectionDegrees);
        SetNumber(_editLaunchThreshold, settings.LaunchSpeedThreshold);
        SetNumber(_editStopSpeed, settings.StopSpeed);
        SetNumber(_editMaxSpeed, settings.MaxSpeed);
        SetNumber(_editMaxFlight, settings.MaxFlightSeconds);

        NativeMethods.SendMessage(
            _comboMode,
            NativeMethods.CB_SETCURSEL,
            (IntPtr)(settings.Mode == CollisionMode.Immovable ? 1 : 0),
            IntPtr.Zero);
        SetChecked(_checkEnabled, settings.Enabled);
        SetChecked(_checkPortal, settings.ScreenPortal);

        UpdateStatus();
    }

    private static void SetChecked(IntPtr checkbox, bool value) =>
        NativeMethods.SendMessage(
            checkbox,
            NativeMethods.BM_SETCHECK,
            (IntPtr)(value ? NativeMethods.BST_CHECKED : 0),
            IntPtr.Zero);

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
                    case IdFun:
                        FillFunPreset();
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
        settings.Gravity = ReadNumber(_editGravity, settings.Gravity);
        settings.GravityDirectionDegrees = ReadNumber(_editGravityDirection, settings.GravityDirectionDegrees);
        settings.LaunchSpeedThreshold = ReadNumber(_editLaunchThreshold, settings.LaunchSpeedThreshold);
        settings.StopSpeed = ReadNumber(_editStopSpeed, settings.StopSpeed);
        settings.MaxSpeed = ReadNumber(_editMaxSpeed, settings.MaxSpeed);
        settings.MaxFlightSeconds = ReadNumber(_editMaxFlight, settings.MaxFlightSeconds);
        settings.Mode = SelectedMode(settings.Mode);
        settings.Enabled = IsChecked(_checkEnabled);
        settings.ScreenPortal = IsChecked(_checkPortal);

        BouncerSettings sanitized = settings.Sanitized();
        _engine.UpdateSettings(sanitized);
        bool saved = SettingsStore.Save(sanitized);
        SyncFromEngine();

        NativeMethods.SetWindowText(
            _status,
            saved
                ? "Saved to " + SettingsStore.FilePath + (SettingsStore.IsPortable ? " (portable)" : string.Empty)
                : "Applied, but writing " + SettingsStore.FilePath + " failed.");
    }

    /// <summary>
    /// Fills the form with the lossless ("Fun") preset: no gravity, no drag, no friction and a
    /// perfectly elastic two-body collision with unlimited speed and flight time. Only the form is
    /// filled; Apply still has to be pressed to use and save the values.
    /// </summary>
    private void FillFunPreset()
    {
        SetNumber(_editDrag, 0);
        SetNumber(_editRestitution, 1);
        SetNumber(_editFriction, 0);
        SetNumber(_editGravity, 0);
        SetNumber(_editGravityDirection, 270);
        SetNumber(_editLaunchThreshold, 10);
        SetNumber(_editStopSpeed, 2);
        SetNumber(_editMaxSpeed, double.PositiveInfinity);
        SetNumber(_editMaxFlight, double.PositiveInfinity);
        NativeMethods.SendMessage(_comboMode, NativeMethods.CB_SETCURSEL, IntPtr.Zero, IntPtr.Zero);

        NativeMethods.SetWindowText(
            _status,
            "Fun preset filled: g = 0, k = 0, e = 1, friction = 0, caps = inf (lossless) - press Apply to use it.");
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
        string text =
            "Moving: " + _engine.ActiveBodies + " / " + _engine.TrackedWindows +
            "  |  k=" + FormatNumber(settings.AirDragPerSecond) +
            "  |  e=" + FormatNumber(settings.Restitution) +
            "  |  g=" + FormatNumber(settings.Gravity) + "@" + FormatNumber(settings.GravityDirectionDegrees) + "deg" +
            "  |  " + (settings.Enabled ? "enabled" : "disabled") +
            (settings.ScreenPortal ? "  |  portal" : string.Empty);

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
            0 => CollisionMode.TwoBody,
            1 => CollisionMode.Immovable,
            _ => fallback,
        };
    }

    private static bool IsChecked(IntPtr checkbox) =>
        (long)NativeMethods.SendMessage(checkbox, NativeMethods.BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) ==
        NativeMethods.BST_CHECKED;

    private static string FormatNumber(double value)
    {
        if (double.IsPositiveInfinity(value))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        if (double.IsNaN(value))
        {
            return "0";
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static void SetNumber(IntPtr edit, double value) =>
        NativeMethods.SetWindowText(edit, FormatNumber(value));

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
            if (text.Length == 0)
            {
                return fallback;
            }

            // double.TryParse does not understand the short spellings; accept the common
            // infinity notations explicitly (invariant culture, any letter case).
            string lower = text.ToLowerInvariant();
            switch (lower)
            {
                case "inf":
                case "+inf":
                case "infinity":
                case "+infinity":
                case "∞":
                    return double.PositiveInfinity;
                case "-inf":
                case "-infinity":
                case "-∞":
                    return double.NegativeInfinity;
            }

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : fallback;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private IntPtr Checkbox(string text, int x, int y, int width)
    {
        IntPtr check = NativeMethods.CreateWindowEx(
            0,
            "BUTTON",
            text,
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            (uint)NativeMethods.BS_AUTOCHECKBOX,
            x,
            y,
            width,
            Scale(22),
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(check, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        return check;
    }

    private IntPtr EditRow(
        string label,
        ref int rowY,
        int labelX,
        int labelWidth,
        int controlX,
        int controlWidth,
        int controlHeight,
        int rowStep)
    {
        Static(label, labelX, rowY + Scale(4), labelWidth, Scale(20));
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

    /// <summary>Height the given text needs at the current font, wrapped at <paramref name="width"/>.</summary>
    private static int MeasureTextHeight(string text, IntPtr font, int width)
    {
        IntPtr dc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr previous = NativeMethods.SelectObject(dc, font);
        NativeMethods.RECT rect = new() { Left = 0, Top = 0, Right = Math.Max(1, width), Bottom = 0 };
        NativeMethods.DrawText(
            dc,
            text,
            -1,
            ref rect,
            NativeMethods.DT_CALCRECT | NativeMethods.DT_WORDBREAK);
        NativeMethods.SelectObject(dc, previous);
        NativeMethods.ReleaseDC(IntPtr.Zero, dc);
        return Math.Max(0, rect.Bottom - rect.Top) + 4;
    }

    /// <summary>Width a single line of text needs at the current font.</summary>
    private static int MeasureLineWidth(string text, IntPtr font)
    {
        IntPtr dc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr previous = NativeMethods.SelectObject(dc, font);
        NativeMethods.RECT rect = new() { Left = 0, Top = 0, Right = 0, Bottom = 0 };
        NativeMethods.DrawText(
            dc,
            text,
            -1,
            ref rect,
            NativeMethods.DT_CALCRECT | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX);
        NativeMethods.SelectObject(dc, previous);
        NativeMethods.ReleaseDC(IntPtr.Zero, dc);
        return Math.Max(0, rect.Right - rect.Left);
    }

    private int Scale(int dip) => (int)Math.Round(dip * _scale);

    private int FontHeight(double points) => -(int)Math.Round(points * 96.0 * _scale / 72.0);
}
