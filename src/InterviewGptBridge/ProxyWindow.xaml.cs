using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using InterviewGptBridge.Services;
using MediaColor = System.Windows.Media.Color;

namespace InterviewGptBridge;

/// <summary>What the user chose at the proxy prompt.</summary>
public sealed record ProxyStartupDecision(bool UseProxy, ProxyEndpoint? Endpoint, bool Remember)
{
    public static ProxyStartupDecision Direct { get; } = new(false, null, false);
}

public partial class ProxyWindow : Window
{
    private bool _loading;
    private bool _testing;

    /// <summary>The endpoint that most recently passed a live test, used to block untested proxies.</summary>
    private string _verifiedSignature = string.Empty;

    /// <summary>Defaults to a direct connection so that closing the window never blocks startup.</summary>
    public ProxyStartupDecision Decision { get; private set; } = ProxyStartupDecision.Direct;

    public ProxyWindow(ProxySettings settings)
    {
        InitializeComponent();
        AltTabWindowHider.HideFromAltTab(this);
        LoadFrom(settings);
    }

    private void LoadFrom(ProxySettings settings)
    {
        _loading = true;

        var endpoint = ProxyConfiguration.ToEndpoint(settings);
        UseProxyCheckBox.IsChecked = settings.Enabled;
        SelectScheme(endpoint.Scheme);
        HostTextBox.Text = endpoint.Host;
        PortTextBox.Text = endpoint.Port > 0
            ? endpoint.Port.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        UsernameTextBox.Text = endpoint.Username;
        ProxyPasswordBox.Password = endpoint.Password;
        RememberCheckBox.IsChecked = settings.RememberChoice;

        _loading = false;
    }

    private void SelectScheme(string scheme)
    {
        foreach (var item in SchemeComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Content as string, scheme, StringComparison.OrdinalIgnoreCase))
            {
                SchemeComboBox.SelectedItem = item;
                return;
            }
        }

        SchemeComboBox.SelectedIndex = 0;
    }

    private ProxyEndpoint ReadEndpoint()
    {
        var scheme = ProxyConfiguration.NormalizeScheme((SchemeComboBox.SelectedItem as ComboBoxItem)?.Content as string);
        _ = int.TryParse(PortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port);

        return ProxyConfiguration.NormalizeEndpoint(new ProxyEndpoint(
            scheme,
            HostTextBox.Text.Trim(),
            port,
            UsernameTextBox.Text.Trim(),
            ProxyPasswordBox.Password,
            string.Empty));
    }

    private void ApplyEndpointToForm(ProxyEndpoint endpoint)
    {
        _loading = true;
        SelectScheme(endpoint.Scheme);
        HostTextBox.Text = endpoint.Host;
        PortTextBox.Text = endpoint.Port > 0
            ? endpoint.Port.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(endpoint.Username))
        {
            UsernameTextBox.Text = endpoint.Username;
        }

        if (!string.IsNullOrEmpty(endpoint.Password))
        {
            ProxyPasswordBox.Password = endpoint.Password;
        }

        _loading = false;
    }

    private static string Signature(ProxyEndpoint endpoint)
    {
        return string.Join('|', endpoint.Origin, endpoint.Username, endpoint.Password);
    }

    private void UseProxyCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        HideStatus();

        if (UseProxyCheckBox.IsChecked == true)
        {
            HostTextBox.Focus();
        }
    }

    private void ProxyField_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        // Paste of host:port or scheme://user:pass@host:port into Host expands into the fields.
        if (ReferenceEquals(sender, HostTextBox) &&
            ProxyConfiguration.TryParseProxyUri(HostTextBox.Text, out var pasted))
        {
            ApplyEndpointToForm(pasted);
        }
        else if (ReferenceEquals(sender, HostTextBox) &&
                 ProxyConfiguration.TrySplitHostPort(HostTextBox.Text, out var host, out var port))
        {
            _loading = true;
            HostTextBox.Text = host;
            PortTextBox.Text = port.ToString(CultureInfo.InvariantCulture);
            _loading = false;
        }

        // Any edit invalidates the previous test, so the proxy has to prove itself again.
        _verifiedSignature = string.Empty;
        HideStatus();
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (UseProxyCheckBox.IsChecked != true)
        {
            ShowStatus("Turn on \"Route the Gemini window through a proxy\" first.", StatusKind.Info);
            return;
        }

        await RunTestAsync().ConfigureAwait(true);
    }

    private async Task<bool> RunTestAsync()
    {
        var endpoint = ReadEndpoint();

        if (!ProxyConfiguration.TryValidate(endpoint, out var validationError))
        {
            ShowStatus(validationError, StatusKind.Error);
            return false;
        }

        SetBusy(true);
        ShowStatus("Testing " + endpoint.Origin + "\u2026", StatusKind.Info);

        try
        {
            var result = await ProxyConfiguration.TestAsync(endpoint).ConfigureAwait(true);

            if (!result.Success)
            {
                _verifiedSignature = string.Empty;
                ShowStatus(result.Message, StatusKind.Error);
                return false;
            }

            if (result.WorkingEndpoint is not null)
            {
                ApplyEndpointToForm(result.WorkingEndpoint);
                endpoint = result.WorkingEndpoint;
            }

            _verifiedSignature = Signature(endpoint);
            ShowStatus(result.Message, result.ChangedTheEgressIp ? StatusKind.Success : StatusKind.Warning);
            return true;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_testing)
        {
            return;
        }

        if (UseProxyCheckBox.IsChecked != true)
        {
            Accept(ProxyStartupDecision.Direct with { Remember = RememberCheckBox.IsChecked == true });
            return;
        }

        var endpoint = ReadEndpoint();

        // Never hand an unproven proxy to the browser: test it now if the values are new.
        if (!string.Equals(_verifiedSignature, Signature(endpoint), StringComparison.Ordinal) &&
            !await RunTestAsync().ConfigureAwait(true))
        {
            return;
        }

        Accept(new ProxyStartupDecision(true, endpoint, RememberCheckBox.IsChecked == true));
    }

    private void ContinueWithoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_testing)
        {
            return;
        }

        Accept(ProxyStartupDecision.Direct with { Remember = RememberCheckBox.IsChecked == true });
    }

    private void Accept(ProxyStartupDecision decision)
    {
        Decision = decision;
        DialogResult = true;
        Close();
    }

    private void SetBusy(bool busy)
    {
        _testing = busy;
        TestButton.IsEnabled = !busy;
        StartButton.IsEnabled = !busy;
        ContinueWithoutButton.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    private enum StatusKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    private void HideStatus()
    {
        StatusPanel.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
    }

    private void ShowStatus(string message, StatusKind kind)
    {
        var (background, border, foreground) = kind switch
        {
            StatusKind.Success => (MediaColor.FromRgb(38, 51, 37), MediaColor.FromRgb(77, 138, 74), MediaColor.FromRgb(217, 247, 215)),
            StatusKind.Warning => (MediaColor.FromRgb(59, 43, 25), MediaColor.FromRgb(168, 112, 44), MediaColor.FromRgb(255, 222, 179)),
            StatusKind.Error => (MediaColor.FromRgb(58, 32, 32), MediaColor.FromRgb(160, 74, 74), MediaColor.FromRgb(255, 205, 205)),
            _ => (MediaColor.FromRgb(27, 31, 38), MediaColor.FromRgb(57, 64, 77), MediaColor.FromRgb(174, 183, 197))
        };

        StatusPanel.Background = new SolidColorBrush(background);
        StatusPanel.BorderBrush = new SolidColorBrush(border);
        StatusText.Foreground = new SolidColorBrush(foreground);
        StatusText.Text = message;
        StatusPanel.Visibility = Visibility.Visible;
    }
}
