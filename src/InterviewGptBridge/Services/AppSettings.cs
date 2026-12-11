namespace InterviewGptBridge.Services;

public sealed class AppSettings
{
    public string? DeviceId { get; set; }
    public bool EnableDevTools { get; set; }
    public int CaptionPollMs { get; set; } = 25;
    public double MainWindowOpacity { get; set; } = 1.0;
    public bool MainWindowClickThrough { get; set; }
    /// <summary>
    /// Off by default so first launch does not download a ~130MB Whisper model or open the
    /// microphone. Users turn this on in Settings when they want spoken-question following.
    /// </summary>
    public bool MainWindowAutoScrollEnabled { get; set; }
    public OverlaySettings Overlay { get; set; } = new();
    public HotKeySettings HotKeys { get; set; } = new();
    public PrivacySettings Privacy { get; set; } = new();
    public LicenseSettings License { get; set; } = new();
    public ProxySettings Proxy { get; set; } = new();
}

/// <summary>
/// Routes the embedded Gemini browser through a single fixed egress IP.
/// </summary>
/// <remarks>
/// <see cref="Password"/> is never written to disk in the clear; it round-trips through
/// <see cref="ProxySecret"/>, which encrypts it to the current Windows user.
/// </remarks>
public sealed class ProxySettings
{
    public bool Enabled { get; set; }

    /// <summary>True once the user has answered the startup prompt at least once.</summary>
    public bool Configured { get; set; }

    /// <summary>When true the startup prompt is skipped and the saved choice is reused.</summary>
    public bool RememberChoice { get; set; }

    public string Scheme { get; set; } = "http";
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Username { get; set; } = string.Empty;

    /// <summary>DPAPI-protected password. Use <see cref="ProxySecret"/> to read and write it.</summary>
    public string ProtectedPassword { get; set; } = string.Empty;

    /// <summary>Hosts that should bypass the proxy, in Chromium's bypass-list format.</summary>
    public string BypassList { get; set; } = string.Empty;
}

public sealed class HotKeySettings
{
    public string ToggleMainWindow { get; set; } = "Ctrl+Alt+M";
    public string ToggleAllWindows { get; set; } = "Ctrl+Alt+H";
    public string ToggleOverlay { get; set; } = "Ctrl+Alt+Down";
    public string ToggleMainClickThrough { get; set; } = "Ctrl+Alt+T";
    public string ToggleCaptionClickThrough { get; set; } = "Ctrl+Alt+C";
    public string IncreaseMainOpacity { get; set; } = "Ctrl+Alt+Right";
    public string DecreaseMainOpacity { get; set; } = "Ctrl+Alt+Left";
    public string IncreaseCaptionOpacity { get; set; } = "Ctrl+Alt+Shift+Right";
    public string DecreaseCaptionOpacity { get; set; } = "Ctrl+Alt+Shift+Left";
    public string IncreaseCaptionFontSize { get; set; } = "Ctrl+Alt+Up";
    public string DecreaseCaptionFontSize { get; set; } = "Ctrl+Alt+Shift+Down";
    public string ToggleCaptionAboveMain { get; set; } = "Ctrl+Alt+A";
    public string ToggleCaptureProtection { get; set; } = "Ctrl+Alt+P";
}

public sealed class OverlaySettings
{
    public double Left { get; set; } = 80;
    public double Top { get; set; } = 80;
    public double Width { get; set; } = 680;
    public double Height { get; set; } = 280;
    public double FontSize { get; set; } = 18;
    public double WindowOpacity { get; set; } = 1.0;
    public bool Topmost { get; set; } = true;
    public bool ClickThrough { get; set; }
    public bool KeepAboveMainWindow { get; set; } = true;
}

public sealed class PrivacySettings
{
    public bool ManualRedactionEnabled { get; set; }
    public bool RedactWhenInactive { get; set; }
    /// <summary>
    /// Default depends on the OS until the user changes it in Settings. See
    /// <see cref="WindowsOsCapabilities.PreferCaptureProtectionByDefault"/>.
    /// </summary>
    public bool SensitiveWindowProtectionEnabled { get; set; } = WindowsOsCapabilities.PreferCaptureProtectionByDefault;
    public bool SensitiveWindowProtectionUserConfigured { get; set; }
}

public sealed class LicenseSettings
{
    public string LicenseKey { get; set; } = string.Empty;
    public string AuthorizedDeviceId { get; set; } = string.Empty;
    public DateTimeOffset? ExpiresUtc { get; set; }
}
