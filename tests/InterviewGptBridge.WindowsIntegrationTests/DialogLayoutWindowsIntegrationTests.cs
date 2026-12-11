using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using InterviewGptBridge.Services;
using Xunit;

namespace InterviewGptBridge.WindowsIntegrationTests;

/// <summary>
/// Guards the WPF dialogs against collapsing to an unusable sliver.
/// </summary>
/// <remarks>
/// Hiding a window from Alt+Tab changes its extended style, which forces the frame to be
/// recalculated. Doing that before the first layout pass makes a window that sizes itself to
/// its content resolve against an unmeasured client area and shrink to a narrow strip. The app
/// has shipped that bug before, so each dialog that hides itself from Alt+Tab is checked here.
/// </remarks>
public sealed class DialogLayoutWindowsIntegrationTests
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    [Fact]
    public void ProxyWindow_LaysOutAtItsDeclaredSizeAndStaysOutOfAltTab()
    {
        RunOnStaThread(() =>
        {
            var window = new ProxyWindow(new ProxySettings());
            ShowOffScreen(window);

            var style = GetWindowLong(new WindowInteropHelper(window).Handle, GwlExStyle);
            Assert.NotEqual(0, style & WsExToolWindow);
            Assert.True(window.ActualWidth > 500, "The proxy prompt collapsed to " + window.ActualWidth + " px wide.");
            Assert.True(window.ActualHeight > 300, "The proxy prompt collapsed to " + window.ActualHeight + " px tall.");

            window.Close();
        });
    }

    [Fact]
    public void SettingsWindow_LaysOutAtItsDeclaredSizeAndAcceptsEveryOption()
    {
        RunOnStaThread(() =>
        {
            var window = new SettingsWindow();
            ShowOffScreen(window);

            // Exercises every named control the panel exposes, including the newer
            // auto-scroll and proxy rows.
            window.LoadFrom(
                new PrivacySettings(),
                new SensitiveWindowProtectionSummary(true, true, "ok", 1, 1, 0, []),
                new OverlaySettings(),
                new HotKeySettings(),
                mainWindowOpacity: 1.0,
                mainWindowAutoScrollEnabled: true,
                proxyStatus: "Gemini connects directly from this computer's own IP address.");

            var style = GetWindowLong(new WindowInteropHelper(window).Handle, GwlExStyle);
            Assert.NotEqual(0, style & WsExToolWindow);
            Assert.True(window.ActualWidth > 500, "The settings panel collapsed to " + window.ActualWidth + " px wide.");
            Assert.True(window.ActualHeight > 300, "The settings panel collapsed to " + window.ActualHeight + " px tall.");

            window.Close();
        });
    }

    private static void ShowOffScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.ShowActivated = false;
        window.Show();

        // Let the Loaded handlers and the first layout pass run before measuring.
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
    }

    private static void RunOnStaThread(Action action)
    {
        if (!Environment.UserInteractive || !OperatingSystem.IsWindows())
        {
            return;
        }

        Exception? failure = null;
        using var completed = new ManualResetEventSlim();

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                completed.Set();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(completed.Wait(TimeSpan.FromSeconds(30)), "The dialog layout test did not complete.");

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
}
