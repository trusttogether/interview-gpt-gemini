namespace InterviewGptBridge.Services;

/// <summary>
/// Features that differ between Windows 10 and Windows 11 for this app.
/// </summary>
/// <remarks>
/// One executable targets both OSes. Live Captions and some compositor assumptions only
/// exist on Windows 11; treating them as always present is what froze Win10 laptops
/// (UI Automation scanning every window forever) and blacked out WebView2.
/// </remarks>
public static class WindowsOsCapabilities
{
    /// <summary>
    /// Windows Live Captions (Win+Ctrl+L) shipped with Windows 11 (build 22000).
    /// </summary>
    public static bool SupportsLiveCaptions =>
        OperatingSystem.IsWindows() && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>
    /// <c>WDA_EXCLUDEFROMCAPTURE</c> needs Windows 10 version 2004 (build 19041) or newer.
    /// </summary>
    public static bool SupportsExcludeFromCapture =>
        OperatingSystem.IsWindows() && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    /// <summary>
    /// Capture-hide is on by default only on Windows 11. On Windows 10 it stays off until the
    /// user opts in, because enabling it at launch with WebView2 often leaves a black Gemini
    /// surface on older GPUs and drivers.
    /// </summary>
    public static bool PreferCaptureProtectionByDefault => SupportsLiveCaptions;

    public static string LiveCaptionsUnavailableMessage =>
        "Windows Live Captions is not available on this PC (Windows 11 required). " +
        "Gemini still works; the caption overlay will stay empty until you run on Windows 11.";
}
