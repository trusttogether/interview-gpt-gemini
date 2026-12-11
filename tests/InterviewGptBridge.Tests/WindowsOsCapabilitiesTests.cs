using InterviewGptBridge.Services;
using Xunit;

namespace InterviewGptBridge.Tests;

public sealed class WindowsOsCapabilitiesTests
{
    [Fact]
    public void PreferCaptureProtectionByDefault_MatchesLiveCaptionsSupport()
    {
        // Capture-hide defaults on only where Live Captions exists (Windows 11). That keeps
        // Windows 10 first launches from enabling WebView2-hostile protection automatically.
        Assert.Equal(
            WindowsOsCapabilities.SupportsLiveCaptions,
            WindowsOsCapabilities.PreferCaptureProtectionByDefault);
    }

    [Fact]
    public void LiveCaptionsUnavailableMessage_IsClearWhenFeatureIsMissing()
    {
        Assert.Contains("Windows 11", WindowsOsCapabilities.LiveCaptionsUnavailableMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NewPrivacySettings_UseOsSafeCaptureDefault()
    {
        var privacy = new PrivacySettings();
        Assert.Equal(WindowsOsCapabilities.PreferCaptureProtectionByDefault, privacy.SensitiveWindowProtectionEnabled);
        Assert.False(privacy.SensitiveWindowProtectionUserConfigured);
    }

    [Fact]
    public void NewAppSettings_LeaveAutoScrollOffUntilTheUserOptsIn()
    {
        Assert.False(new AppSettings().MainWindowAutoScrollEnabled);
    }
}
