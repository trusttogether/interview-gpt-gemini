<#
.SYNOPSIS
    End-to-end check that the proxy prompt works and that the ChatGPT browser really uses the proxy.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $ProxyPort = 18080,
    [string] $OutDir = 'E:\interview_gpt\artifacts\proxy-verify',
    # Report the prompt's size and stop. Used to check the dialog lays out correctly.
    [switch] $RectOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not ('DpiAware' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class DpiAware
{
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    // PowerShell is DPI unaware by default. On a scaled desktop that makes every screen
    // coordinate virtualised, so CopyFromScreen silently captures the wrong region.
    public static void Enable()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(new IntPtr(-4))) { return; }
        }
        catch (EntryPointNotFoundException) { }
        SetProcessDPIAware();
    }
}
'@
}

[DpiAware]::Enable()

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$proxyLog = Join-Path $OutDir 'proxy-connect.log'
Remove-Item $proxyLog -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- mini proxy
if (-not ('MiniProxy' -as [type])) {
    Add-Type @'
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Minimal CONNECT-only proxy. Enough for a browser tunnelling TLS, and it records
// every host it is asked to reach so a test can prove traffic really went through it.
public static class MiniProxy
{
    private static TcpListener _listener;
    private static string _logPath;

    public static void Start(int port, string logPath)
    {
        _logPath = logPath;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        var thread = new Thread(AcceptLoop) { IsBackground = true };
        thread.Start();
    }

    private static void Log(string line)
    {
        lock (typeof(MiniProxy))
        {
            File.AppendAllText(_logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine);
        }
    }

    private static void AcceptLoop()
    {
        while (true)
        {
            try
            {
                var client = _listener.AcceptTcpClient();
                var thread = new Thread(() => Handle(client)) { IsBackground = true };
                thread.Start();
            }
            catch { return; }
        }
    }

    private static void Handle(TcpClient client)
    {
        try
        {
            var clientStream = client.GetStream();
            var requestLine = ReadLine(clientStream);
            if (requestLine == null) { client.Close(); return; }

            while (true)
            {
                var header = ReadLine(clientStream);
                if (string.IsNullOrEmpty(header)) { break; }
            }

            var parts = requestLine.Split(' ');
            if (parts.Length < 2 || !parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                Log("REJECT " + requestLine);
                client.Close();
                return;
            }

            Log("CONNECT " + parts[1]);

            var target = parts[1].Split(':');
            var host = target[0];
            var port = target.Length > 1 ? int.Parse(target[1]) : 443;

            var server = new TcpClient();
            server.Connect(host, port);

            var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
            clientStream.Write(ok, 0, ok.Length);
            clientStream.Flush();

            var serverStream = server.GetStream();
            var pump = new Thread(() => Relay(clientStream, serverStream)) { IsBackground = true };
            pump.Start();
            Relay(serverStream, clientStream);

            server.Close();
            client.Close();
        }
        catch (Exception ex)
        {
            Log("ERROR " + ex.Message);
            try { client.Close(); } catch { }
        }
    }

    private static string ReadLine(NetworkStream stream)
    {
        var builder = new StringBuilder();
        while (true)
        {
            var b = stream.ReadByte();
            if (b < 0) { return builder.Length == 0 ? null : builder.ToString(); }
            if (b == '\n') { return builder.ToString().TrimEnd('\r'); }
            builder.Append((char)b);
        }
    }

    private static void Relay(NetworkStream from, NetworkStream to)
    {
        var buffer = new byte[16384];
        try
        {
            int read;
            while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                to.Write(buffer, 0, read);
                to.Flush();
            }
        }
        catch { }
    }
}
'@ -ReferencedAssemblies System.Net.Primitives, System.Net.Sockets, System.IO.FileSystem, System.Threading, System.Runtime.Extensions
}

[MiniProxy]::Start($ProxyPort, $proxyLog)
Write-Host "mini proxy listening on 127.0.0.1:$ProxyPort"

# ---------------------------------------------------------------- UIA helpers
$auto = [System.Windows.Automation.AutomationElement]

function Find-Window([int] $ProcessId, [string] $Name, [int] $TimeoutMs = 45000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        $condition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $ProcessId)),
            (New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, $Name)))
        $element = $auto::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 400
    }
    return $null
}

function Find-Element($Root, [string] $AutomationId, [int] $TimeoutMs = 10000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        $condition = New-Object System.Windows.Automation.PropertyCondition($auto::AutomationIdProperty, $AutomationId)
        $element = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 300
    }
    throw "element not found: $AutomationId"
}

function Set-Value($Element, [string] $Text) {
    $pattern = $Element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($Text)
}

function Invoke-Element($Element) {
    $pattern = $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}

function Toggle-On($Element) {
    $pattern = $Element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($pattern.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $pattern.Toggle() }
}

if (-not ('WindowRect' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class WindowRect
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}
'@
}

function Save-WindowImage($Element, [string] $Path) {
    $uia = $Element.Current.BoundingRectangle
    $rect = New-Object WindowRect+RECT
    [void][WindowRect]::GetWindowRect([IntPtr] $Element.Current.NativeWindowHandle, [ref] $rect)
    $x = $rect.Left
    $y = $rect.Top
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    Write-Host ("  rect: win32={0},{1} {2}x{3}  uia={4}" -f $x, $y, $w, $h, $uia)
    if ($w -le 0 -or $h -le 0) { Write-Host "cannot capture $Path (window has no size)"; return }
    # PrintWindow asks the window to redraw itself, so the capture is correct even when
    # another application happens to sit in front of it.
    $bitmap = New-Object System.Drawing.Bitmap($w, $h)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    $printed = [WindowRect]::PrintWindow([IntPtr] $Element.Current.NativeWindowHandle, $hdc, 2)
    $graphics.ReleaseHdc($hdc)
    if (-not $printed) {
        $graphics.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    }
    $graphics.Dispose()
    $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Host "saved $Path ($w x $h)"
}

# ---------------------------------------------------------------- run the app
$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id)"

try {
    $dialog = Find-Window -ProcessId $proc.Id -Name 'Network Connection'
    if (-not $dialog) { throw 'the proxy prompt never appeared' }
    Write-Host 'PASS: proxy prompt appeared at startup'
    Start-Sleep -Milliseconds 800
    Save-WindowImage $dialog (Join-Path $OutDir '1-prompt.png')
    if ($RectOnly) { return }

    # 1. A deliberately dead proxy must be refused.
    Toggle-On (Find-Element $dialog 'UseProxyCheckBox')
    Set-Value (Find-Element $dialog 'HostTextBox') '127.0.0.1'
    Set-Value (Find-Element $dialog 'PortTextBox') '1'
    Invoke-Element (Find-Element $dialog 'TestButton')
    Start-Sleep -Seconds 12
    $status = (Find-Element $dialog 'StatusText').Current.Name
    Write-Host "dead proxy status: $status"
    Save-WindowImage $dialog (Join-Path $OutDir '2-bad-proxy.png')

    # 2. The live local proxy must be accepted.
    Set-Value (Find-Element $dialog 'PortTextBox') "$ProxyPort"
    Invoke-Element (Find-Element $dialog 'TestButton')
    Start-Sleep -Seconds 20
    $status = (Find-Element $dialog 'StatusText').Current.Name
    Write-Host "live proxy status: $status"
    Save-WindowImage $dialog (Join-Path $OutDir '3-good-proxy.png')

    # 3. Accept it and confirm the browser actually tunnels through the proxy.
    Invoke-Element (Find-Element $dialog 'StartButton')
    Write-Host 'clicked Start; waiting for the browser to load'
    Start-Sleep -Seconds 45

    Write-Host '--- proxy CONNECT log ---'
    if (Test-Path $proxyLog) { Get-Content $proxyLog | Select-Object -First 40 } else { Write-Host '(empty)' }
    Write-Host '--- end log ---'

    $main = Find-Window -ProcessId $proc.Id -Name 'Interview GPT Bridge' -TimeoutMs 5000
    if ($main) { Save-WindowImage $main (Join-Path $OutDir '4-main-window.png') }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
