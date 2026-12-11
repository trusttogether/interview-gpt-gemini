using System.Threading;
using System.Windows;
using InterviewGptBridge.Licensing;
using InterviewGptBridge.Services;
using Forms = System.Windows.Forms;

namespace InterviewGptBridge;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private NativeMainForm? _mainForm;
    private bool _ownsSingleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _singleInstanceMutex = new Mutex(true, "InterviewGptBridge.SingleInstance", out var createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Forms.Application.EnableVisualStyles();
        Forms.Application.SetCompatibleTextRenderingDefault(false);

#if !NO_LICENSE
        if (!AuthorizeDevice())
        {
            Shutdown();
            return;
        }
#endif

        ConfigureProxy();

        _mainForm = new NativeMainForm();
        _mainForm.Show();
    }

    /// <summary>
    /// Asks how the Gemini window should reach the internet, before the browser is created.
    /// </summary>
    /// <remarks>
    /// This has to run before <see cref="NativeMainForm"/> exists. WebView2 takes its proxy from
    /// command-line arguments supplied when the browser environment is created, and that happens
    /// once per process, so the answer cannot be applied later without restarting.
    /// </remarks>
    private static void ConfigureProxy()
    {
        var settingsStore = new SettingsStore();
        var settings = settingsStore.Load();
        settings.Proxy ??= new ProxySettings();

        if (settings.Proxy.Configured && settings.Proxy.RememberChoice)
        {
            return;
        }

        var proxyWindow = new ProxyWindow(settings.Proxy);
        proxyWindow.ShowDialog();
        var decision = proxyWindow.Decision;

        settings = settingsStore.Load();
        settings.Proxy ??= new ProxySettings();
        settings.Proxy.Configured = true;
        settings.Proxy.RememberChoice = decision.Remember;
        settings.Proxy.Enabled = decision.UseProxy;

        if (decision.Endpoint is not null)
        {
            ProxyConfiguration.CopyToSettings(decision.Endpoint, settings.Proxy);
        }

        settingsStore.Save(settings);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainForm?.Dispose();
        _mainForm = null;

        if (_ownsSingleInstanceMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static bool AuthorizeDevice()
    {
        var settingsStore = new SettingsStore();
        var settings = settingsStore.Load();
        settings.License ??= new LicenseSettings();

        var deviceId = DeviceIdentity.GetStableDeviceHash();
        var validation = LicenseKeyService.Validate(settings.License.LicenseKey, deviceId);
        if (validation.IsValid)
        {
            SaveLicenseMetadata(settingsStore, settings, deviceId, settings.License.LicenseKey, validation.ExpiresUtc);
            return true;
        }

        var statusMessage = string.IsNullOrWhiteSpace(settings.License.LicenseKey)
            ? "Unknown device. Copy this device key and enter a license key to continue."
            : validation.Message;
        var licenseWindow = new LicenseWindow(deviceId, statusMessage);
        if (licenseWindow.ShowDialog() != true || string.IsNullOrWhiteSpace(licenseWindow.AcceptedLicenseKey))
        {
            return false;
        }

        settings = settingsStore.Load();
        settings.License ??= new LicenseSettings();
        SaveLicenseMetadata(settingsStore, settings, deviceId, licenseWindow.AcceptedLicenseKey, licenseWindow.AcceptedExpiresUtc);
        return true;
    }

    private static void SaveLicenseMetadata(
        SettingsStore settingsStore,
        AppSettings settings,
        string deviceId,
        string licenseKey,
        DateTimeOffset? expiresUtc)
    {
        settings.License.LicenseKey = licenseKey.Trim();
        settings.License.AuthorizedDeviceId = LicenseKeyService.NormalizeDeviceId(deviceId);
        settings.License.ExpiresUtc = expiresUtc;
        settingsStore.Save(settings);
    }
}
