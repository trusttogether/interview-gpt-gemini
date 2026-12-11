using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace InterviewGptBridge.Services;

/// <summary>
/// Local HTTP CONNECT proxy that forwards through an upstream SOCKS5 proxy with username/password.
/// </summary>
/// <remarks>
/// Chromium / WebView2 cannot authenticate to SOCKS5. Browsers like ixBrowser do this with their
/// own stack. We listen on loopback without auth, speak SOCKS5 with credentials to the real
/// proxy, and point WebView2 at <c>http://127.0.0.1:port</c>.
/// </remarks>
public sealed class Socks5AuthBridge : IDisposable
{
    private readonly ProxyEndpoint _upstream;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    private Socks5AuthBridge(ProxyEndpoint upstream, TcpListener listener)
    {
        _upstream = upstream;
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    public ProxyEndpoint LocalEndpoint => new("http", "127.0.0.1", Port, string.Empty, string.Empty, string.Empty);

    public static bool NeedsBridge(ProxyEndpoint endpoint)
    {
        return endpoint.Scheme == "socks5" && endpoint.HasCredentials;
    }

    public static Socks5AuthBridge Start(ProxyEndpoint upstream)
    {
        if (!NeedsBridge(upstream))
        {
            throw new InvalidOperationException("A SOCKS5 bridge is only needed for SOCKS5 proxies that require a username and password.");
        }

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var bridge = new Socks5AuthBridge(upstream, listener);
        _ = bridge.AcceptLoopAsync(bridge._lifetime.Token);
        return bridge;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        try
        {
            _listener.Stop();
        }
        catch
        {
        }

        _lifetime.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;
                var accepted = client;
                _ = Task.Run(() => HandleClientAsync(accepted, cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch
            {
                client?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            await using var clientStream = client.GetStream();
            try
            {
                var requestLine = await ReadLineAsync(clientStream, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                {
                    return;
                }

                while (true)
                {
                    var header = await ReadLineAsync(clientStream, cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(header))
                    {
                        break;
                    }
                }

                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsciiAsync(clientStream, "HTTP/1.1 405 Method Not Allowed\r\nConnection: close\r\n\r\n", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var authority = parts[1];
                var colon = authority.LastIndexOf(':');
                if (colon <= 0 ||
                    colon == authority.Length - 1 ||
                    !int.TryParse(authority[(colon + 1)..], out var targetPort))
                {
                    await WriteAsciiAsync(clientStream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var targetHost = authority[..colon];

                using var upstream = new TcpClient { NoDelay = true };
                await upstream.ConnectAsync(_upstream.Host, _upstream.Port, cancellationToken).ConfigureAwait(false);
                await using var upstreamStream = upstream.GetStream();
                await Socks5ConnectAsync(
                        upstreamStream,
                        targetHost,
                        targetPort,
                        _upstream.Username,
                        _upstream.Password,
                        cancellationToken)
                    .ConfigureAwait(false);

                await WriteAsciiAsync(clientStream, "HTTP/1.1 200 Connection Established\r\n\r\n", cancellationToken)
                    .ConfigureAwait(false);

                var upload = RelayAsync(clientStream, upstreamStream, cancellationToken);
                var download = RelayAsync(upstreamStream, clientStream, cancellationToken);
                await Task.WhenAny(upload, download).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    await WriteAsciiAsync(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n", CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }

    private static async Task Socks5ConnectAsync(
        NetworkStream stream,
        string host,
        int port,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        await stream.WriteAsync(new byte[] { 0x05, 0x02, 0x00, 0x02 }, cancellationToken).ConfigureAwait(false);

        var method = new byte[2];
        await ReadExactAsync(stream, method, cancellationToken).ConfigureAwait(false);
        if (method[0] != 0x05)
        {
            throw new InvalidOperationException("The SOCKS5 proxy returned an unexpected version.");
        }

        if (method[1] == 0x02)
        {
            var userBytes = Encoding.UTF8.GetBytes(username);
            var passBytes = Encoding.UTF8.GetBytes(password);
            if (userBytes.Length > 255 || passBytes.Length > 255)
            {
                throw new InvalidOperationException("The proxy username or password is too long for SOCKS5.");
            }

            var auth = new byte[3 + userBytes.Length + passBytes.Length];
            auth[0] = 0x01;
            auth[1] = (byte)userBytes.Length;
            Buffer.BlockCopy(userBytes, 0, auth, 2, userBytes.Length);
            auth[2 + userBytes.Length] = (byte)passBytes.Length;
            Buffer.BlockCopy(passBytes, 0, auth, 3 + userBytes.Length, passBytes.Length);
            await stream.WriteAsync(auth, cancellationToken).ConfigureAwait(false);

            var authReply = new byte[2];
            await ReadExactAsync(stream, authReply, cancellationToken).ConfigureAwait(false);
            if (authReply[1] != 0x00)
            {
                throw new InvalidOperationException("The SOCKS5 proxy rejected the username or password.");
            }
        }
        else if (method[1] != 0x00)
        {
            throw new InvalidOperationException("The SOCKS5 proxy does not accept username/password authentication.");
        }

        var hostBytes = Encoding.UTF8.GetBytes(host);
        if (hostBytes.Length > 255)
        {
            throw new InvalidOperationException("The destination host name is too long for SOCKS5.");
        }

        var request = new byte[7 + hostBytes.Length];
        request[0] = 0x05;
        request[1] = 0x01;
        request[2] = 0x00;
        request[3] = 0x03;
        request[4] = (byte)hostBytes.Length;
        Buffer.BlockCopy(hostBytes, 0, request, 5, hostBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(5 + hostBytes.Length), (ushort)port);
        await stream.WriteAsync(request, cancellationToken).ConfigureAwait(false);

        var replyHeader = new byte[4];
        await ReadExactAsync(stream, replyHeader, cancellationToken).ConfigureAwait(false);
        if (replyHeader[1] != 0x00)
        {
            throw new InvalidOperationException("The SOCKS5 proxy could not open the destination (code " + replyHeader[1] + ").");
        }

        switch (replyHeader[3])
        {
            case 0x01:
                await ReadExactAsync(stream, new byte[4 + 2], cancellationToken).ConfigureAwait(false);
                break;
            case 0x03:
                var length = new byte[1];
                await ReadExactAsync(stream, length, cancellationToken).ConfigureAwait(false);
                await ReadExactAsync(stream, new byte[length[0] + 2], cancellationToken).ConfigureAwait(false);
                break;
            case 0x04:
                await ReadExactAsync(stream, new byte[16 + 2], cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException("The SOCKS5 proxy returned an unknown address type.");
        }
    }

    private static async Task RelayAsync(NetworkStream from, NetworkStream to, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await from.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    return;
                }

                await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read <= 0)
            {
                throw new EndOfStreamException("The SOCKS5 proxy closed the connection early.");
            }

            offset += read;
        }
    }

    private static async Task<string?> ReadLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder(128);
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                return builder.Length == 0 ? null : builder.ToString();
            }

            var ch = (char)one[0];
            if (ch == '\n')
            {
                return builder.ToString().TrimEnd('\r');
            }

            builder.Append(ch);
            if (builder.Length > 8_192)
            {
                throw new InvalidOperationException("Proxy request line was too long.");
            }
        }
    }

    private static async Task WriteAsciiAsync(NetworkStream stream, string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}
