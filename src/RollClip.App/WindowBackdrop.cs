using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RollClip.App;

/// <summary>Applies native Windows 11 DWM rounded corners, dark mode, subtle titanium border,
/// and Acrylic/Mica system backdrop when running live on the desktop.</summary>
internal static class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtMainWindow = 2;      // Mica
    private const int DwmsbtTransientWindow = 3; // Acrylic
    private const int ObsidianBorderColorRef = 0x0034302E; // BGR for #2E3034 cool obsidian chrome

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    public static void Apply(Window window, bool enableSystemBackdrop)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0)
                return;

            var darkMode = 1;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            var corner = DwmwcpRound;
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            var borderColor = ObsidianBorderColorRef;
            _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));

            if (!enableSystemBackdrop)
                return;

            var backdrop = DwmsbtTransientWindow;
            var hr = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                backdrop = DwmsbtMainWindow;
                hr = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }

            if (hr == 0)
            {
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                if (DwmExtendFrameIntoClientArea(handle, ref margins) == 0 &&
                    HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
                {
                    target.BackgroundColor = Colors.Transparent;
                    window.Background = Brushes.Transparent;
                }
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows builds fall back gracefully to the dark obsidian window brush.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
}
