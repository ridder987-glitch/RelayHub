using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// Construct only for the external HTTPS listener. The log runs on a worker thread.
public sealed class NetworkWatch : IDisposable
{
    private readonly Action<string> log;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Task worker;
    private int disposed;
    private volatile string status = "Checking network";
    public string Status => status;

    // Windows 10 2004 and newer. These are connectivity hints, not a test of
    // whether an inbound player can reach the server.
    internal enum Level { Unknown, None, Local, Internet, Limited, Hidden }

    // Supply all external inputs together so an offline test never touches
    // live notifications, the user's saved IP address or the real network.
    internal sealed record Inputs(Func<Level> LevelNow, Func<long> Clock,
        Func<int, CancellationToken, Task<bool>> Wait, HttpMessageHandler Handler, string Storage);
    private readonly Inputs? inputs;
    private long Now => inputs?.Clock() ?? Environment.TickCount64;
    internal Task Completion => worker;

    [StructLayout(LayoutKind.Sequential)]
    private struct NetworkHint
    {
        public Level Connectivity;
        public int Cost;
        public byte ApproachingLimit, OverLimit, Roaming;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetNetworkConnectivityHint(out NetworkHint hint);

    private static Level WindowsLevel()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return Level.None;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
                GetNetworkConnectivityHint(out var hint) == 0)
                return hint.Connectivity;
        }
        catch (Exception ex) when (ex is NetworkInformationException or SocketException or PlatformNotSupportedException
                                   or DllNotFoundException or EntryPointNotFoundException) { }
        return Level.Unknown;
    }

    public NetworkWatch(Action<string> log) : this(log, null) { }

    internal NetworkWatch(Action<string> log, Inputs? inputs)
    {
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.inputs = inputs;
        worker = Task.Run(async () => {
            try { await MonitorAsync(stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception) { Publish("Network monitoring unavailable"); }
        });
    }

    private void Changed(object? sender, EventArgs args)
    {
        // Coalesce notifications while a lookup is already running.
        try { wake.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private void Report(string message)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try { log(message); }
        catch (Exception) { /* A closing dashboard must not fault the worker. */ }
    }

    private void Publish(string text, string? message = null)
    {
        if (status == text) return;
        status = text;
        Report(message ?? text);
    }

    private static string? ParseAddress(string input)
    {
        string value = input.Trim();
        if (!IPAddress.TryParse(value, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            value != ip.ToString() || IPAddress.IsLoopback(ip)) return null;
        var b = ip.GetAddressBytes();
        if (b[0] is 0 or 10 or >= 224 || (b[0] == 169 && b[1] == 254) ||
            (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
            (b[0] == 100 && b[1] is >= 64 and <= 127)) return null;
        return value;
    }

    private static async Task<(string? Address, bool Reachable)> LookupAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync("https://api.ipify.org/", ct);
            if (response.StatusCode != HttpStatusCode.OK) return (null, true);
            return (ParseAddress(await response.Content.ReadAsStringAsync(ct)), true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        { }

        // A single failed IP service does not imply an outage. Any HTTPS
        // response from an independent host confirms outbound connectivity.
        ct.ThrowIfCancellationRequested();
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, "https://www.microsoft.com/");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, probe.Token);
            return (null, true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, false); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        { return (null, false); }
    }

    private static string? ReadSaved(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length <= 64 ? ParseAddress(File.ReadAllText(path)) : null;
    }

    private static void Save(string path, string address)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, address);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private async Task MonitorAsync(CancellationToken ct)
    {
        bool addressEvents = false, availabilityEvents = false;
        try
        {
            try
            {
                if (inputs == null)
                {
                    NetworkChange.NetworkAddressChanged += Changed;
                    addressEvents = true;
                    NetworkChange.NetworkAvailabilityChanged += Changed;
                    availabilityEvents = true;
                }
            }
            catch (Exception ex) when (ex is NetworkInformationException or SocketException or PlatformNotSupportedException)
            { Report("Network notifications unavailable. Checking Windows periodically."); }

            string folder = inputs?.Storage ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string? path = folder.Length == 0 ? null : Path.Combine(folder, "RelayHubData", "last-ip.txt");
            string? saved = null;
            bool storageError = path == null;
            try { if (path != null) saved = ReadSaved(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { storageError = true; }
            if (storageError) Report("Could not read the saved IPv4 address.");
            string? previous = saved;

            using var http = new HttpClient(inputs?.Handler ?? new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromSeconds(5)
            }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 64 };

            Level lastLevel = Level.Unknown;
            long due = 0, earliest = 0;
            int retrySeconds = 30, failedPairs = 0;
            bool notified = false, recovering = false, disconnected = false;
            while (!ct.IsCancellationRequested)
            {
                Level current = inputs?.LevelNow() ?? WindowsLevel();
                long now = Now;
                if (current == Level.None)
                {
                    Publish("Windows reports no network connection");
                    disconnected = true;
                    failedPairs = 0;
                    retrySeconds = 30;
                    due = 0;
                }
                else
                {
                    // Recheck after a route change. Bound bursts of adapter events.
                    if (notified || current != lastLevel) due = Math.Min(due, Math.Max(now, earliest));
                    if (now >= due)
                    {
                        var (address, reachable) = await LookupAsync(http, ct);
                        ct.ThrowIfCancellationRequested();
                        now = Now;
                        earliest = now + 15000;
                        failedPairs = reachable ? 0 : failedPairs + 1;
                        if (reachable && disconnected)
                        {
                            Report("Network restored.");
                            disconnected = false;
                        }
                        if (address == null)
                        {
                            if (failedPairs >= 2) disconnected = true;
                            Publish(reachable ? "Online. IPv4 unavailable. Retrying" : current switch
                            {
                                Level.Local => "Windows reports local network only",
                                Level.Limited => "Windows reports limited Internet",
                                _ when failedPairs >= 2 => "Internet appears unreachable. Retrying",
                                _ => "Checking Internet access. Retrying"
                            });
                            recovering = true;
                            due = now + retrySeconds * 1000L;
                            retrySeconds = Math.Min(retrySeconds * 2, 900);
                        }
                        else
                        {
                            string text = $"Public IPv4 {address}";
                            string message = previous != null && previous != address
                                ? $"Public IP changed to {address}"
                                : text;
                            if (recovering) Report("IPv4 check restored.");
                            Publish(text, message);
                            recovering = disconnected = false;
                            previous = address;
                            due = now + 900000;
                            retrySeconds = 30;
                            if (path != null && saved != address)
                            {
                                try
                                {
                                    Save(path, address);
                                    saved = address;
                                    if (storageError) Report("IPv4 address storage restored.");
                                    storageError = false;
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                                {
                                    if (!storageError) Report("Could not save the public IPv4 address.");
                                    storageError = true;
                                }
                            }
                        }
                    }
                }
                lastLevel = current;
                // Internet access can change without a new adapter address.
                int wait = current == Level.None ? 10000 : (int)Math.Clamp(due - Now, 1, 10000);
                notified = await (inputs?.Wait(wait, ct) ?? wake.WaitAsync(wait, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (addressEvents) NetworkChange.NetworkAddressChanged -= Changed;
            if (availabilityEvents) NetworkChange.NetworkAvailabilityChanged -= Changed;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        _ = ReleaseAsync();
    }

    private async Task ReleaseAsync()
    {
        try { await worker.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally
        {
            wake.Dispose();
            stop.Dispose();
        }
    }
}


