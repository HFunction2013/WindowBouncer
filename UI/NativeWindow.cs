using System.Runtime.InteropServices;

namespace WindowBouncer.UI;

/// <summary>
/// Minimal Win32 window wrapper: one registered window class per derived type, and a static
/// window procedure that dispatches to <see cref="OnMessage"/> through an HWND map.
/// </summary>
internal abstract class NativeWindow : IDisposable
{
    private static readonly Dictionary<IntPtr, NativeWindow> Windows = new();
    private static readonly Win32.NativeMethods.WndProc StaticProc = Dispatch;

    protected IntPtr Handle { get; private set; }

    protected abstract string ClassName { get; }

    /// <summary>Icon used for the window class (the tray icon supplies its own).</summary>
    protected IntPtr WindowIcon { get; set; }

    protected IntPtr CreateWindow(uint style, uint exStyle, string title, int width, int height)
    {
        IntPtr instance = Win32.NativeMethods.GetModuleHandle(null);

        Win32.NativeMethods.WNDCLASSEXW wc = new()
        {
            cbSize = 80, // sizeof(WNDCLASSEXW) on x64
            style = Win32.NativeMethods.CS_HREDRAW | Win32.NativeMethods.CS_VREDRAW,
            lpfnWndProc = StaticProc,
            hInstance = instance,
            hIcon = WindowIcon,
            hCursor = Win32.NativeMethods.LoadCursor(IntPtr.Zero, (IntPtr)Win32.NativeMethods.IDC_ARROW),
            hbrBackground = Win32.NativeMethods.ColorBtnFaceBrush,
            lpszClassName = ClassName,
            hIconSm = WindowIcon,
            lpszMenuName = string.Empty,
        };

        Win32.NativeMethods.RegisterClassEx(ref wc);

        Handle = Win32.NativeMethods.CreateWindowEx(
            exStyle, ClassName, title, style, 0, 0, width, height, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

        if (Handle != IntPtr.Zero)
        {
            Windows[Handle] = this;
        }

        return Handle;
    }

    private static IntPtr Dispatch(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Windows.TryGetValue(hwnd, out NativeWindow? window))
        {
            return window.OnMessage(msg, wParam, lParam);
        }

        return Win32.NativeMethods.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    protected abstract IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam);

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            Win32.NativeMethods.DestroyWindow(Handle);
            Windows.Remove(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
