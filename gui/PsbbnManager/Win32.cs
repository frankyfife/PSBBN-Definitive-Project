using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PsbbnManager;

internal static class Win32
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Dark title bar to match the rest of the window.</summary>
    public static void DarkTitleBar(Window window)
    {
        void Apply()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int on = 1;
            DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
            int color = 0x001A1412; // BGR of the window background
            DwmSetWindowAttribute(handle, 35, ref color, sizeof(int));
        }

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply();
        else window.SourceInitialized += (_, _) => Apply();
    }
}
