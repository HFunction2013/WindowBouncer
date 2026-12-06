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

    private static readonly string[] FieldLabels =
    {
        "Air drag k (1/s)",
        "Restitution e (0..1)",
        "Tangential friction (0..1)",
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

    private static string HintText =>
        "Release a dragged window while the pointer still moves and it keeps gliding. " +
        "Speed decays as exp(-k*t), so k = 2.5 loses about 92 % of the velocity per second.\n" +
        "Screen edges and other windows act as obstacles: the velocity along the collision " +
        "normal is resolved with restitution e, the tangential part is damped by the friction value.\n" +
        "With e = 1 a two-body impact conserves mechanical energy; with e < 1 part of it is absorbed.\n" +
        "Only ordinary resizable application windows can be pushed; maximised windows, dialogs and the shell stay solid.\n" +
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
        int clientWidth = Math.Max(
            Scale(ClientWidthDip),
            controlX + Math.Max(comboWidth, controlWidth) + margin);
        int hintWidth = clientWidth - 2 * margin;

        // The dialog height follows from the measured hint height.
        int hintHeight = MeasureTextHeight(hintText, _font, hintWidth);

        int controlHeight = Scale(24);
        int rowStep = Scale(32);
        int rowsTop = hintTop + hintHeight + Scale(12);
        int statusTop = rowsTop + rowStep * 9;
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
        _editLaunchThreshold = EditRow(FieldLabels[3], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editStopSpeed = EditRow(FieldLabels[4], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editMaxSpeed = EditRow(FieldLabels[5], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);
        _editMaxFlight = EditRow(FieldLabels[6], ref rowY, labelX, labelWidth, controlX, controlWidth, controlHeight, rowStep);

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

        _checkEnabled = NativeMethods.CreateWindowEx(
            0,
            "BUTTON",
            "Effect enabled",
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_TABSTOP |
            (uint)NativeMethods.BS_AUTOCHECKBOX,
            labelX,
            rowY,
            labelWidth,
            Scale(22),
            Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        NativeMethods.SendMessage(_checkEnabled, NativeMethods.WM_SETFONT, _font, (IntPtr)1);
        rowY += rowStep;

        _status = Static(string.Empty, labelX, statusTop, _clientWidth - 2 * margin, Scale(22));

        int buttonY = buttonTop;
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

        NativeMethods.SendMessage(
            _comboMode,
            NativeMethods.CB_SETCURSEL,
            (IntPtr)(settings.Mode == CollisionMode.Immovable ? 1 : 0),
            IntPtr.Zero);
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
                ? "Saved to " + SettingsStore.FilePath + (SettingsStore.IsPortable ? " (portable)" : string.Empty)
                : "Applied, but writing " + SettingsStore.FilePath + " failed.");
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
            0 => CollisionMode.TwoBody,
            1 => CollisionMode.Immovable,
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
