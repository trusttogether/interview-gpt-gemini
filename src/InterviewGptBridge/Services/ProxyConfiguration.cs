using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace InterviewGptBridge.Services;

/// <summary>A proxy as the user typed it, before it is handed to the browser.</summary>
public sealed record ProxyEndpoint(
    string Scheme,
    string Host,
    int Port,
    string Username,
    string Password,
    string BypassList)
{
    public bool HasCredentials => !string.IsNullOrWhiteSpace(Username);

    public string Authority => Host + ":" + Port.ToString(CultureInfo.InvariantCulture);

    public string Origin => Scheme + "://" + Authority;
}

/// <summary>Outcome of sending a real request through the proxy.</summary>
public sealed record ProxyTestResult(
    bool Success,
    string Message,
    string EgressIp,
    string DirectIp,
    ProxyEndpoint? WorkingEndpoint = null)
{
    public bool ChangedTheEgressIp =>
        Success &&
        !string.IsNullOrWhiteSpace(EgressIp) &&
        !string.IsNullOrWhiteSpace(DirectIp) &&
        !string.Equals(EgressIp, DirectIp, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Turns proxy settings into Chromium command-line arguments and verifies they actually work.
/// </summary>
public static class ProxyConfiguration
{
    /// <summary>Schemes Chromium accepts for <c>--proxy-server</c>.</summary>
    public static IReadOnlyList<string> SupportedSchemes { get; } = ["http", "https", "socks5"];

    private const string EchoUrl = "https://api.ipify.org";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(25);
    private static readonly Regex HostPortRegex = new(
        @"^(?<host>\[[^\]]+\]|[^:\s]+):(?<port>\d{1,5})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ProxyEndpoint ToEndpoint(ProxySettings settings)
    {
        return NormalizeEndpoint(new ProxyEndpoint(
            NormalizeScheme(settings.Scheme),
            (settings.Host ?? string.Empty).Trim(),
            settings.Port,
            (settings.Username ?? string.Empty).Trim(),
            ProxySecret.Unprotect(settings.ProtectedPassword),
            (settings.BypassList ?? string.Empty).Trim()));
    }

    public static void CopyToSettings(ProxyEndpoint endpoint, ProxySettings settings)
    {
        var normalized = NormalizeEndpoint(endpoint);
        settings.Scheme = NormalizeScheme(normalized.Scheme);
        settings.Host = normalized.Host.Trim();
        settings.Port = normalized.Port;
        settings.Username = normalized.Username.Trim();
        settings.ProtectedPassword = ProxySecret.Protect(normalized.Password);
        settings.BypassList = normalized.BypassList.Trim();
    }

    public static string NormalizeScheme(string? scheme)
    {
        var normalized = (scheme ?? string.Empty).Trim().ToLowerInvariant();
        // Providers label CONNECT proxies as "HTTPS"; Chromium and HttpClient expect the http
        // proxy scheme for that. True TLS-to-proxy is rare and almost never what residential
        // / ixBrowser users mean.
        if (normalized is "https" or "httpsproxy")
        {
            return "http";
        }

        return SupportedSchemes.Contains(normalized) ? normalized : "http";
    }

    /// <summary>
    /// Fills host/port/user/password when the user pastes a full proxy URL or <c>host:port</c>.
    /// </summary>
    public static ProxyEndpoint NormalizeEndpoint(ProxyEndpoint endpoint)
    {
        var scheme = NormalizeScheme(endpoint.Scheme);
        var host = (endpoint.Host ?? string.Empty).Trim();
        var port = endpoint.Port;
        var username = (endpoint.Username ?? string.Empty).Trim();
        var password = endpoint.Password ?? string.Empty;

        if (TryParseProxyUri(host, out var parsed))
        {
            scheme = NormalizeScheme(string.IsNullOrWhiteSpace(parsed.Scheme) ? scheme : parsed.Scheme);
            host = parsed.Host;
            if (parsed.Port > 0)
            {
                port = parsed.Port;
            }

            if (!string.IsNullOrWhiteSpace(parsed.Username))
            {
                username = parsed.Username;
            }

            if (!string.IsNullOrEmpty(parsed.Password))
            {
                password = parsed.Password;
            }
        }
        else if (port <= 0 && TrySplitHostPort(host, out var splitHost, out var splitPort))
        {
            host = splitHost;
            port = splitPort;
        }

        return new ProxyEndpoint(scheme, host, port, username, password, (endpoint.BypassList ?? string.Empty).Trim());
    }

    public static bool TryParseProxyUri(string? text, out ProxyEndpoint parsed)
    {
        parsed = new ProxyEndpoint("http", string.Empty, 0, string.Empty, string.Empty, string.Empty);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (!value.Contains("://", StringComparison.Ordinal) &&
            !value.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var user = Uri.UnescapeDataString(uri.UserInfo.Contains(':')
            ? uri.UserInfo[..uri.UserInfo.IndexOf(':')]
            : uri.UserInfo);
        var pass = string.Empty;
        if (uri.UserInfo.Contains(':'))
        {
            pass = Uri.UnescapeDataString(uri.UserInfo[(uri.UserInfo.IndexOf(':') + 1)..]);
        }

        var host = uri.IdnHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            host = uri.Host.Trim('[', ']');
        }

        parsed = new ProxyEndpoint(
            NormalizeScheme(uri.Scheme),
            host,
            uri.IsDefaultPort ? 0 : uri.Port,
            user,
            pass,
            string.Empty);
        return !string.IsNullOrWhiteSpace(host);
    }

    public static bool TrySplitHostPort(string text, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        var match = HostPortRegex.Match((text ?? string.Empty).Trim());
        if (!match.Success)
        {
            return false;
        }

        host = match.Groups["host"].Value.Trim('[', ']');
        return int.TryParse(match.Groups["port"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
               && port is >= 1 and <= 65535
               && !string.IsNullOrWhiteSpace(host);
    }

    /// <summary>
    /// Checks the values are usable by the browser, not merely well formed.
    /// </summary>
    public static bool TryValidate(ProxyEndpoint endpoint, out string error)
    {
        endpoint = NormalizeEndpoint(endpoint);

        if (string.IsNullOrWhiteSpace(endpoint.Host))
        {
            error = "Enter the proxy host.";
            return false;
        }

        if (endpoint.Host.Contains('/', StringComparison.Ordinal) &&
            !endpoint.Host.Contains("://", StringComparison.Ordinal))
        {
            error = "Enter the host only, for example proxy.example.com, without a path.";
            return false;
        }

        if (endpoint.Port is < 1 or > 65535)
        {
            error = "Enter a port between 1 and 65535.";
            return false;
        }

        if (!SupportedSchemes.Contains(endpoint.Scheme) && endpoint.Scheme != "http")
        {
            error = "Choose http or socks5 (https proxies should use Type http).";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(endpoint.Username) && string.IsNullOrEmpty(endpoint.Password))
        {
            error = "Enter the proxy password, or clear the username if the proxy needs no sign-in.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Builds the Chromium arguments that pin every request in the browser to the proxy.
    /// </summary>
    /// <remarks>
    /// Values are not wrapped in quotes. WebView2 feeds this string to Chromium's command-line
    /// parser; quoted values often become a literal host named <c>"http://...</c> and every
    /// request fails while the same proxy works in other browsers.
    /// </remarks>
    public static string BuildBrowserArguments(ProxyEndpoint endpoint)
    {
        endpoint = NormalizeEndpoint(endpoint);
        var arguments = new StringBuilder();
        arguments.Append("--proxy-server=").Append(endpoint.Origin);

        if (!string.IsNullOrWhiteSpace(endpoint.BypassList))
        {
            arguments.Append(" --proxy-bypass-list=").Append(endpoint.BypassList.Trim());
        }

        return arguments.ToString();
    }

    /// <summary>
    /// Endpoint Chromium should use. Authenticated SOCKS5 is rewritten to a local HTTP bridge.
    /// </summary>
    public static ProxyEndpoint ResolveBrowserEndpoint(ProxyEndpoint endpoint, Socks5AuthBridge? bridge)
    {
        endpoint = NormalizeEndpoint(endpoint);
        if (bridge is not null && Socks5AuthBridge.NeedsBridge(endpoint))
        {
            return bridge.LocalEndpoint;
        }

        return endpoint;
    }

    /// <summary>
    /// Sends a real request through the proxy and reports the address the internet sees.
    /// </summary>
    public static async Task<ProxyTestResult> TestAsync(ProxyEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        endpoint = NormalizeEndpoint(endpoint);
        if (!TryValidate(endpoint, out var validationError))
        {
            return new ProxyTestResult(false, validationError, string.Empty, string.Empty, null);
        }

        var directIp = await TryGetDirectIpAsync(cancellationToken).ConfigureAwait(false);

        var primary = await TryRequestThroughProxyAsync(endpoint, cancellationToken).ConfigureAwait(false);
        if (primary.Success)
        {
            return BuildSuccess(primary.EgressIp, directIp, endpoint, fallbackHint: null);
        }

        // Residential providers often list the same host as socks5 in dashboards while the port
        // also speaks HTTP CONNECT (what Chrome extensions and many "HTTP" modes use).
        if (endpoint.Scheme == "socks5")
        {
            var asHttp = endpoint with { Scheme = "http" };
            var httpAttempt = await TryRequestThroughProxyAsync(asHttp, cancellationToken).ConfigureAwait(false);
            if (httpAttempt.Success)
            {
                return BuildSuccess(
                    httpAttempt.EgressIp,
                    directIp,
                    asHttp,
                    "This proxy works as Type http (not socks5). The form was updated to http.");
            }
        }
        else if (endpoint.Scheme == "http" && endpoint.HasCredentials)
        {
            var asSocks = endpoint with { Scheme = "socks5" };
            var socksAttempt = await TryRequestThroughProxyAsync(asSocks, cancellationToken).ConfigureAwait(false);
            if (socksAttempt.Success)
            {
                return BuildSuccess(
                    socksAttempt.EgressIp,
                    directIp,
                    asSocks,
                    "This proxy works as Type socks5. The form was updated to socks5.");
            }
        }

        return new ProxyTestResult(
            false,
            "Could not reach the internet through the proxy: " + primary.Error,
            string.Empty,
            directIp,
            null);
    }

    private static ProxyTestResult BuildSuccess(string egressIp, string directIp, ProxyEndpoint endpoint, string? fallbackHint)
    {
        var core = string.IsNullOrWhiteSpace(directIp)
            ? "Proxy works via " + endpoint.Origin + ". Gemini will appear to come from " + egressIp + "."
            : string.Equals(egressIp, directIp, StringComparison.OrdinalIgnoreCase)
                ? "The proxy connected, but traffic still leaves from your own address (" + egressIp +
                  "). This proxy is not changing your IP."
                : "Proxy works via " + endpoint.Origin + ". Gemini will appear to come from " + egressIp +
                  " instead of your own address (" + directIp + ").";

        if (!string.IsNullOrWhiteSpace(fallbackHint))
        {
            core += " " + fallbackHint;
        }

        return new ProxyTestResult(true, core, egressIp, directIp, endpoint);
    }

    private static async Task<(bool Success, string EgressIp, string Error)> TryRequestThroughProxyAsync(
        ProxyEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            using var handler = CreateHandler(endpoint);
            using var client = new HttpClient(handler) { Timeout = TestTimeout };
            var egressIp = (await client.GetStringAsync(EchoUrl, cancellationToken).ConfigureAwait(false)).Trim();
            if (string.IsNullOrWhiteSpace(egressIp))
            {
                return (false, string.Empty, "the address check returned nothing");
            }

            return (true, egressIp, string.Empty);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, string.Empty, "timed out after " + TestTimeout.TotalSeconds + " seconds");
        }
        catch (HttpRequestException ex)
        {
            var reason = ex.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
                ? "the proxy rejected the username or password"
                : ex.Message;
            return (false, string.Empty, reason);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    private static HttpClientHandler CreateHandler(ProxyEndpoint endpoint)
    {
        var proxyUri = new Uri(endpoint.Origin);
        var proxy = new WebProxy(proxyUri)
        {
            BypassProxyOnLocal = false,
            UseDefaultCredentials = false
        };

        var handler = new HttpClientHandler
        {
            Proxy = proxy,
            UseProxy = true,
            UseDefaultCredentials = false,
            CheckCertificateRevocationList = false
        };

        if (!endpoint.HasCredentials)
        {
            return handler;
        }

        var credential = new NetworkCredential(endpoint.Username, endpoint.Password);
        // SOCKS5 uses these credentials for the SOCKS handshake. HTTP proxies use them for
        // Proxy-Authorization / Basic challenges.
        proxy.Credentials = credential;
        handler.DefaultProxyCredentials = credential;
        handler.PreAuthenticate = endpoint.Scheme is "http" or "https";

        if (endpoint.Scheme is "http" or "https")
        {
            try
            {
                var cache = new CredentialCache { { proxyUri, "Basic", credential } };
                proxy.Credentials = cache;
            }
            catch (ArgumentException)
            {
                proxy.Credentials = credential;
            }
        }

        return handler;
    }

    private static async Task<string> TryGetDirectIpAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            return (await client.GetStringAsync(EchoUrl, cancellationToken).ConfigureAwait(false)).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }
}
