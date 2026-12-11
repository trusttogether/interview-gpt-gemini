using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace InterviewGptBridge.Services;

public static class WindowOpacityController
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const string IntermediateD3DWindowClass = "Intermediate D3D Window";
    private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr lParam);

    public const double MinimumOpacity = 0.0;
    public const double MaximumOpacity = 1.0;

    public static double Normalize(double opacity)
    {
        return double.IsFinite(opacity)
            ? Math.Clamp(opacity, MinimumOpacity, MaximumOpacity)
            : MaximumOpacity;
    }

    public static byte ToAlpha(double opacity)
    {
        return (byte)Math.Round(Normalize(opacity) * 255, MidpointRounding.AwayFromZero);
    }

    public static bool IsFullyOpaque(double opacity)
    {
        return ToAlpha(opacity) == byte.MaxValue;
    }

    public static void Apply(Window window, double opacity)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        Apply(hwnd, opacity);
    }

    public static void ApplyWindowTree(Window window, double opacity)
    {
        ApplyWindowTree(new WindowInteropHelper(window).Handle, opacity);
    }

    /// <summary>
    /// Applies <paramref name="opacity"/> to <paramref name="hwnd"/> and the app's own
    /// descendants, layering them only while the window is actually translucent.
    /// </summary>
    /// <remarks>
    /// A fully opaque host must carry no WS_EX_LAYERED: WebView2 paints through
    /// DirectComposition, and a layered parent leaves a black hole where the page should be.
    /// Chromium's own children are a different matter. The Intermediate D3D Window and
    /// Chrome_RenderWidgetHostHWND already carry WS_EX_LAYERED / WS_EX_TRANSPARENT because
    /// that is how the compositor presents the page. Walking those windows on the opacity
    /// timer — which fires again after NavigationCompleted, about a second after Gemini
    /// first paints — strips the style Chromium set and the page goes black. App-owned
    /// children still fade and un-fade; browser compositor windows are left alone.
    /// </remarks>
    public static void ApplyWindowTree(IntPtr hwnd, double opacity)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (IsFullyOpaque(opacity))
        {
            if (!IsBrowserCompositorWindow(hwnd))
            {
                ClearLayeredStyle(hwnd);
            }

            EnumChildWindows(hwnd, (childHwnd, _) =>
            {
                if (!IsBrowserCompositorWindow(childHwnd))
                {
                    ClearLayeredStyle(childHwnd);
                }

                return true;
            }, IntPtr.Zero);
            return;
        }

        if (!IsBrowserCompositorWindow(hwnd))
        {
            Apply(hwnd, opacity);
        }

        EnumChildWindows(hwnd, (childHwnd, _) =>
        {
            if (!IsBrowserCompositorWindow(childHwnd))
            {
                Apply(childHwnd, opacity);
            }

            return true;
        }, IntPtr.Zero);
    }

    /// <summary>
    /// True for the HWNDs Chromium creates under WebView2. Those windows own their own
    /// layered and transparent styles; mutating them blanks the page.
    /// </summary>
    public static bool IsBrowserCompositorWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var className = new StringBuilder(256);
        if (GetClassName(hwnd, className, className.Capacity) == 0)
        {
            return false;
        }

        return IsBrowserCompositorClass(className.ToString());
    }

    public static bool IsBrowserCompositorClass(string? className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        return className.StartsWith("Chrome_", StringComparison.Ordinal)
            || className.Equals(IntermediateD3DWindowClass, StringComparison.Ordinal);
    }

    public static void ClearLayeredStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(hwnd, GwlExStyle);
        if ((style & WsExLayered) != 0)
        {
            SetWindowLong(hwnd, GwlExStyle, style & ~WsExLayered);
        }
    }

    public static void Apply(IntPtr hwnd, double opacity)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(hwnd, GwlExStyle);
        if ((style & WsExLayered) == 0)
        {
            SetWindowLong(hwnd, GwlExStyle, style | WsExLayered);
        }

        SetLayeredWindowAttributes(hwnd, 0, ToAlpha(opacity), LwaAlpha);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowProc enumProc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
}
