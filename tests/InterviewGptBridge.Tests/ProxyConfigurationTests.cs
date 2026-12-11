using InterviewGptBridge.Services;
using Xunit;

namespace InterviewGptBridge.Tests;

public sealed class ProxyConfigurationTests
{
    private static ProxyEndpoint Endpoint(
        string scheme = "http",
        string host = "proxy.example.com",
        int port = 8080,
        string username = "",
        string password = "",
        string bypassList = "") =>
        new(scheme, host, port, username, password, bypassList);

    [Fact]
    public void TryValidate_AcceptsAnAnonymousHttpProxy()
    {
        Assert.True(ProxyConfiguration.TryValidate(Endpoint(), out var error));
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryValidate_AcceptsAnAuthenticatedHttpProxy()
    {
        Assert.True(ProxyConfiguration.TryValidate(Endpoint(username: "user", password: "secret"), out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TryValidate_RejectsAMissingHost(string host)
    {
        Assert.False(ProxyConfiguration.TryValidate(Endpoint(host: host), out var error));
        Assert.Contains("host", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void TryValidate_RejectsAPortOutsideTheValidRange(int port)
    {
        Assert.False(ProxyConfiguration.TryValidate(Endpoint(port: port), out _));
    }

    [Fact]
    public void TryValidate_AcceptsSocks5WithCredentials_BecauseTheAppBridgesThemForChromium()
    {
        Assert.True(ProxyConfiguration.TryValidate(
            Endpoint(scheme: "socks5", username: "user", password: "secret"),
            out _));
    }

    [Fact]
    public void TryValidate_AcceptsSocks5WithoutCredentials()
    {
        Assert.True(ProxyConfiguration.TryValidate(Endpoint(scheme: "socks5", port: 1080), out _));
    }

    [Fact]
    public void TryValidate_RejectsAUsernameWithoutAPassword()
    {
        Assert.False(ProxyConfiguration.TryValidate(Endpoint(username: "user"), out _));
    }

    [Fact]
    public void BuildBrowserArguments_PinsTheBrowserToTheProxyOriginWithoutQuotes()
    {
        var arguments = ProxyConfiguration.BuildBrowserArguments(Endpoint());

        Assert.Equal("--proxy-server=http://proxy.example.com:8080", arguments);
    }

    [Fact]
    public void BuildBrowserArguments_IncludesTheBypassListWhenOneIsSet()
    {
        var arguments = ProxyConfiguration.BuildBrowserArguments(Endpoint(bypassList: "*.internal.test"));

        Assert.Equal(
            "--proxy-server=http://proxy.example.com:8080 --proxy-bypass-list=*.internal.test",
            arguments);
    }

    [Fact]
    public void BuildBrowserArguments_OmitsCredentialsWhichChromiumCannotAcceptOnTheCommandLine()
    {
        var arguments = ProxyConfiguration.BuildBrowserArguments(Endpoint(username: "user", password: "secret"));

        Assert.DoesNotContain("user", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HTTP", "http")]
    [InlineData("https", "http")]
    [InlineData(" socks5 ", "socks5")]
    [InlineData("ftp", "http")]
    [InlineData(null, "http")]
    public void NormalizeScheme_MapsHttpsProvidersToHttpConnect(string? scheme, string expected)
    {
        Assert.Equal(expected, ProxyConfiguration.NormalizeScheme(scheme));
    }

    [Fact]
    public void NormalizeEndpoint_SplitsHostPortPaste()
    {
        var normalized = ProxyConfiguration.NormalizeEndpoint(Endpoint(host: "1.2.3.4:8000", port: 0));

        Assert.Equal("1.2.3.4", normalized.Host);
        Assert.Equal(8000, normalized.Port);
    }

    [Fact]
    public void TryParseProxyUri_ReadsResidentialStyleUrl()
    {
        Assert.True(ProxyConfiguration.TryParseProxyUri(
            "socks5://user-session-1:secret@gate.provider.com:1080",
            out var parsed));

        Assert.Equal("socks5", parsed.Scheme);
        Assert.Equal("gate.provider.com", parsed.Host);
        Assert.Equal(1080, parsed.Port);
        Assert.Equal("user-session-1", parsed.Username);
        Assert.Equal("secret", parsed.Password);
    }

    [Fact]
    public void TryParseProxyUri_ReadsUserAtHostWithoutScheme()
    {
        Assert.True(ProxyConfiguration.TryParseProxyUri("user:pass@1.2.3.4:8080", out var parsed));
        Assert.Equal("http", parsed.Scheme);
        Assert.Equal("1.2.3.4", parsed.Host);
        Assert.Equal(8080, parsed.Port);
        Assert.Equal("user", parsed.Username);
        Assert.Equal("pass", parsed.Password);
    }

    [Fact]
    public void Socks5AuthBridge_NeedsBridgeOnlyForAuthenticatedSocks5()
    {
        Assert.True(Socks5AuthBridge.NeedsBridge(Endpoint(scheme: "socks5", username: "u", password: "p")));
        Assert.False(Socks5AuthBridge.NeedsBridge(Endpoint(scheme: "socks5")));
        Assert.False(Socks5AuthBridge.NeedsBridge(Endpoint(username: "u", password: "p")));
    }

    [Fact]
    public void SettingsRoundTrip_RestoresTheEndpointAndKeepsThePasswordOutOfPlainText()
    {
        var endpoint = Endpoint(username: "user", password: "secret", bypassList: "*.internal.test");
        var settings = new ProxySettings();

        ProxyConfiguration.CopyToSettings(endpoint, settings);

        Assert.DoesNotContain("secret", settings.ProtectedPassword, StringComparison.Ordinal);
        Assert.Equal(endpoint, ProxyConfiguration.ToEndpoint(settings));
    }

    [Fact]
    public void ToEndpoint_TreatsAnUnreadableStoredPasswordAsAbsent()
    {
        var settings = new ProxySettings
        {
            Host = "proxy.example.com",
            Port = 8080,
            ProtectedPassword = "not-valid-base64-or-dpapi"
        };

        Assert.Equal(string.Empty, ProxyConfiguration.ToEndpoint(settings).Password);
    }
}
