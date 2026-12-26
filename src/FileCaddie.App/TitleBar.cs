using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileCaddie.App;

/// <summary>Darkens title bars along with the dark theme. WPF only does this by itself on Windows 11.</summary>
internal static partial class TitleBar
{
    public static void FollowTheme(Window window) => window.SourceInitialized += (_, _) =>
    {
        const int settingChange = 0x1A;
        var source = (HwndSource)PresentationSource.FromVisual(window);
        source.AddHook((nint _, int message, nint _, nint _, ref bool _) =>
        {
            if (message == settingChange)
            {
                // Later, once WPF has switched its own colors.
                window.Dispatcher.InvokeAsync(() => Apply(window, source.Handle), DispatcherPriority.Background);
            }

            return 0;
        });
        Apply(window, source.Handle);
    };

    private static void Apply(Window window, nint handle)
    {
        const int useImmersiveDarkMode = 20;
        var isDark = !SystemParameters.HighContrast &&
            window.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color: { R: > 128, G: > 128 } };
        var value = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, useImmersiveDarkMode, ref value, sizeof(int));
    }

    [LibraryImport("dwmapi")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
