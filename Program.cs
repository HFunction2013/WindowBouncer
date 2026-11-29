using WindowBouncer.Core;
using WindowBouncer.UI;
using WindowBouncer.Win32;

namespace WindowBouncer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Single instance: a second copy would fight over the same windows.
        using Mutex mutex = new(true, @"Local\WindowBouncer.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.PerMonitorAwareV2);

        BouncerSettings settings = SettingsStore.Load();
        BouncerEngine engine = new(settings);

        // The tray icon and the dialog icon both come from the icon embedded in this executable.
        IntPtr largeIcon;
        IntPtr smallIcon;
        bool ownsIcons = true;
        string executable = Environment.ProcessPath ?? "WindowBouncer.exe";
        if (NativeMethods.ExtractIconEx(executable, 0, out largeIcon, out smallIcon, 1) < 1)
        {
            largeIcon = NativeMethods.LoadIcon(IntPtr.Zero, (IntPtr)NativeMethods.IDI_APPLICATION);
            smallIcon = largeIcon;
            ownsIcons = false;
        }

        SettingsWindow? settingsWindow = null;

        void OpenSettings()
        {
            settingsWindow ??= new SettingsWindow(engine, largeIcon);
            settingsWindow.ShowDialog();
        }

        TrayIcon? tray = null;
        tray = new TrayIcon(
            smallIcon,
            () => engine.Settings.Enabled,
            () =>
            {
                BouncerSettings updated = engine.Settings.Clone();
                updated.Enabled = !updated.Enabled;
                engine.UpdateSettings(updated);
                SettingsStore.Save(engine.Settings);
                settingsWindow?.SyncFromEngine();
            },
            OpenSettings,
            () =>
            {
                tray!.Remove();
                NativeMethods.PostQuitMessage(0);
            });

        engine.Start();

        if (args.Any(argument => argument.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            OpenSettings();
        }

        try
        {
            while (NativeMethods.GetMessage(out NativeMethods.MSG message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        finally
        {
            engine.Dispose();
            settingsWindow?.Dispose();
            tray?.Remove();
            tray?.Dispose();
            if (ownsIcons && largeIcon != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(largeIcon);
                NativeMethods.DestroyIcon(smallIcon);
            }
        }

        return 0;
    }
}
