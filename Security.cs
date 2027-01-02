using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;

internal sealed record BanEntry(string Ip, DateTimeOffset? Until);

internal sealed class Security : IDisposable
{
    private const int MaxAddresses = 4096, History = 100, LogBytes = 1024 * 1024;
    private readonly string directory, banPath, logPath;
    private readonly Func<DateTimeOffset> utc;
    private readonly Func<long> ticks;
    private readonly object edits = new(), gate = new();
    // Published snapshots are never modified. Saving to disk never holds the request lock.
    private volatile Dictionary<string, BanEntry> bans;
    private readonly Dictionary<string, Client> clients = new();
    private readonly LinkedList<string> recent = new();
    private readonly Queue<string> history = new();
    private readonly Queue<long> logBudget = new();
    private long nextCapacityNotice;
    private readonly Channel<string> pending = Channel.CreateBounded<string>(
        new BoundedChannelOptions(256) { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Task writer;
    private bool disposed;

    private sealed class Client(LinkedListNode<string> node)
    {
        internal readonly LinkedListNode<string> Node = node;
        internal long Last, NextLimit, NextBanned;
        internal Queue<(string Reason, long Until)>? Reports;
        internal readonly Queue<long> Sync=new(), Burst = new(), Requests = new(), Creates = new(),
            Joins = new(), Relays = new();
    }

    internal Security(string? directory = null)
        : this(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RelayHubData"), () => DateTimeOffset.UtcNow, () => Environment.TickCount64) { }

    internal Security(string directory, Func<DateTimeOffset> utc, Func<long> ticks)
    {
        this.directory = directory;
        this.utc = utc;
        this.ticks = ticks;
        banPath = Path.Combine(directory, "bans.json");
        logPath = Path.Combine(directory, "security.log");
        bans = LoadBans();
        ReadTail(logPath + ".1");
        ReadTail(logPath);
        writer = Task.Run(WriteLog);
    }

    private static string Address(string ip)
    {
        string text = ip.Trim();
        if (!IPAddress.TryParse(text, out var address) ||
            (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != text))
            throw new ArgumentException("Enter a complete IP address.", nameof(ip));
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
    }

    private static bool Active(BanEntry ban, DateTimeOffset now) => ban.Until == null || ban.Until > now;

    private Dictionary<string, BanEntry> LoadBans()
    {
        var entries = new Dictionary<string, BanEntry>();
        try
        {
            using var stream = File.OpenRead(banPath);
            if (stream.Length > LogBytes) throw new InvalidDataException("Ban file too large.");
            var stored = JsonSerializer.Deserialize<BanEntry[]>(stream);
            if (stored == null || stored.Length > MaxAddresses)
                throw new InvalidDataException("Invalid ban list.");
            var now = utc();
            foreach (var entry in stored)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Ip))
                    throw new InvalidDataException("Invalid ban entry.");
                string ip = Address(entry.Ip);
                if (Active(entry, now))
                    entries.Add(ip, new BanEntry(ip, entry.Until?.ToUniversalTime()));
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid bans.json. Restore the ban list before starting.", ex);
        }
        return entries;
    }

    private void Save(Dictionary<string, BanEntry> next)
    {
        Directory.CreateDirectory(directory);
        string tmp = banPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next.Values);
                stream.Flush(true);
            }
            File.Move(tmp, banPath, true);
            bans = next;
        }
        finally
        {
            try { File.Delete(tmp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal BanEntry[] Bans()
    {
        var now = utc();
        return bans.Values.Where(b => Active(b, now)).OrderBy(b => b.Ip, StringComparer.Ordinal).ToArray();
    }

    internal bool IsBanned(string ip) => bans.TryGetValue(Address(ip), out var ban) && Active(ban, utc());

    internal void Ban(string ip, TimeSpan? duration)
    {
        ip = Address(ip);
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        lock (edits)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var next = Bans().ToDictionary(b => b.Ip);
            if (next.Count >= MaxAddresses && !next.ContainsKey(ip))
                throw new InvalidOperationException("Ban list is full.");
            DateTimeOffset? until = duration.HasValue ? utc().Add(duration.Value) : null;
            next[ip] = new BanEntry(ip, until);
            Save(next);
            lock (gate) Record(ip, until.HasValue ? $"Banned until {until:yyyy-MM-dd HH:mm:ss} UTC" : "Permanent ban");
        }
    }

    // Batch automatic bans so one sweep needs at most one atomic disk write.
    internal string[] BanTemporary(IEnumerable<string> addresses)
    {
        lock (edits)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var next = Bans().ToDictionary(b => b.Ip);
            var added = new List<string>();
            var until = utc().AddMinutes(10);
            foreach (string address in addresses)
            {
                if (next.Count >= MaxAddresses) break;
                string ip = Address(address);
                if (next.ContainsKey(ip)) continue;
                next.Add(ip, new BanEntry(ip, until));
                added.Add(ip);
            }
            if (added.Count > 0)
            {
                Save(next);
                lock (gate) foreach (var ip in added.Take(16)) Record(ip, "Automatic 10-minute multiplayer ban");
            }
            return added.ToArray();
        }
    }

    internal bool Unban(string ip)
    {
        ip = Address(ip);
        lock (edits)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var next = Bans().ToDictionary(b => b.Ip);
            if (!next.Remove(ip)) return false;
            Save(next);
            lock (gate) Record(ip, "Ban removed");
            return true;
        }
    }

    // Sliding windows only retain accepted timestamps. Denials never prolong
    // the penalty, and an address behind NAT never receives an automatic ban.
    private static bool Take(Queue<long> window, long now, int max, int period = 60000)
    {
        while (window.TryPeek(out var first) && now - first >= period) window.Dequeue();
        if (window.Count >= max) return false;
        window.Enqueue(now);
        return true;
    }

    private Client? Track(string ip, long now)
    {
        if (clients.TryGetValue(ip, out var client))
        {
            recent.Remove(client.Node);
            recent.AddLast(client.Node);
        }
        else
        {
            if (clients.Count >= MaxAddresses)
            {
                string oldest = recent.First!.Value;
                if (now - clients[oldest].Last < 60000)
                {
                    Notice(ip, "Address limit", now, ref nextCapacityNotice);
                    return null;
                }
                recent.RemoveFirst();
                clients.Remove(oldest);
            }
            clients.Add(ip, client = new Client(recent.AddLast(ip)));
        }
        client.Last = now;
        return client;
    }

    // Pass only Connection.RemoteIpAddress and the request's method and path.
    // Neither forwarded headers nor any client-provided name affect this key.
    internal int Check(string ip, string method, string path)
    {
        ip = Address(ip);
        lock (gate)
        {
            long now = ticks();
            var c = Track(ip, now);
            if (bans.TryGetValue(ip, out var ban) && Active(ban, utc()))
            {
                if (c != null) Notice(ip, "Banned request", now, ref c.NextBanned);
                return 403;
            }
            if (c == null) return 429;
            string? reason = null;
            if(method=="POST" && path.StartsWith("/v2/rooms/") && path.EndsWith("/sync")){
                if(Take(c.Sync,now,250,1000))return 0;
                reason="Sync limit";
            }
            else if (!Take(c.Burst, now, 64, 1000)) reason = "Request burst";
            else if (!Take(c.Requests, now, 240)) reason = "Request limit";
            else if (method == "POST" && (path == "/v1/rooms" || path=="/v2/rooms") && !Take(c.Creates, now, 36))
                reason = "Create limit";
            else if (path.StartsWith("/v1/rooms/", StringComparison.Ordinal)||path.StartsWith("/v2/rooms/"))
            {
                if (method == "POST" && path.EndsWith("/join", StringComparison.Ordinal) && !Take(c.Joins, now, 60))
                    reason = "Join limit";
                else if (path.EndsWith("/relay", StringComparison.Ordinal) && !Take(c.Relays, now, 60))
                    reason = "Relay limit";
            }
            if (reason == null) return 0;
            Notice(ip, reason, now, ref c.NextLimit);
            return 429;
        }
    }

    // Callers supply a fixed internal reason, never tokens, invitation codes or request bodies.
    internal void Report(string ip, string reason)
    {
        ip = Address(ip);
        lock (gate)
        {
            long now = ticks();
            var client = Track(ip, now);
            if (client == null) return;
            // Coalesce repetitions without hiding a different incident
            // (e.g. a denied connection followed by an oversized message).
            var reports = client.Reports ??= new();
            while (reports.TryPeek(out var item) && item.Until <= now) reports.Dequeue();
            if (reports.Count >= 8 || reports.Any(r => r.Reason == reason) ||
                !Take(logBudget, now, 180)) return;
            reports.Enqueue((reason, now + 10000));
            Record(ip, reason);
        }
    }

    private void Notice(string ip, string reason, long now, ref long next)
    {
        if (now < next || !Take(logBudget, now, 180)) return;
        next = now + 10000;
        Record(ip, reason);
    }

    private void Record(string ip, string reason)
    {
        var now = utc();
        string safe = new string(reason.Take(256).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        Remember(now, ip, safe);
        pending.Writer.TryWrite($"{now:O}\t{ip}\t{safe}\n");
    }

    private void Remember(DateTimeOffset time, string ip, string reason)
    {
        if (history.Count >= History) history.Dequeue();
        history.Enqueue($"{time.ToLocalTime():MM-dd HH:mm:ss}  {ip}  {reason}");
    }

    internal string[] Events()
    {
        lock (gate) return history.Reverse().ToArray();
    }

    private void ReadTail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool skip = stream.Length > 128 * 1024;
            if (skip) stream.Seek(-128 * 1024, SeekOrigin.End);
            using var reader = new StreamReader(stream);
            if (skip) reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split('\t');
                if (fields.Length == 3 && DateTimeOffset.TryParseExact(fields[0], "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var time)) Remember(time, fields[1], fields[2]);
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Remember(utc(), "-", "Security log unreadable");
        }
    }

    private async Task WriteLog()
    {
        bool failed = false;
        await foreach (string line in pending.Reader.ReadAllAsync())
        {
            try
            {
                Directory.CreateDirectory(directory);
                var file = new FileInfo(logPath);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > LogBytes)
                    File.Move(logPath, logPath + ".1", true);
                File.AppendAllText(logPath, line, Encoding.UTF8);
                failed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!failed) lock (gate) Remember(utc(), "-", "Security log write failed");
                failed = true;
            }
        }
    }

    public void Dispose()
    {
        lock (edits)
        {
            if (disposed) return;
            disposed = true;
            pending.Writer.TryComplete();
        }
        writer.GetAwaiter().GetResult();
    }
}

#if DEBUG
internal static class SecurityTests
{
    internal static string Run()
    {
        static void Verify(bool ok, string text)
        {
            if (!ok) throw new InvalidOperationException("Security check failed: " + text);
        }
        var folder = Directory.CreateTempSubdirectory("3ds-security-");
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        long ms = 0;
        Security Open() => new(folder.FullName, () => epoch.AddMilliseconds(ms), () => ms);
        const string a = "192.0.2.3", b = "198.51.100.8";
        try
        {
            using (var s = Open())
            {
                void Limit(string method, string path, int limit, int reset)
                {
                    for (int i = 0; i < limit; ++i)
                    {
                        if (limit == 240 && i > 0 && i % 60 == 0) ms += 1000;
                        Verify(s.Check(a, method, path) == 0, path + " allowed");
                    }
                    Verify(s.Check("::ffff:" + a, method, path) == 429, path + " throttle");
                    Verify(s.Check(b, method, path) == 0 && !s.IsBanned(a), "address isolation");
                    ms += reset;
                    Verify(s.Check(a, method, path) == 0, path + " cooldown");
                    ms += 61000;
                }
                Limit("GET", "/", 64, 1000);
                Limit("GET", "/v1/rooms", 240, 60000);
                Limit("POST", "/v1/rooms", 36, 60000);
                Limit("POST", "/v1/rooms/id/join", 60, 60000);
                Limit("GET", "/v1/rooms/id/relay", 60, 60000);

                int accepted = 0;
                Parallel.For(0, 128, _ =>
                {
                    if (s.Check(a, "GET", "/") == 0) System.Threading.Interlocked.Increment(ref accepted);
                });
                Verify(accepted == 64, "concurrent burst");
                ms += 61000;
                for (int i = 0; i < 4096; i++)
                    Verify(s.Check($"10.1.{i / 256}.{i % 256}", "GET", "/") == 0, "capacity");
                Verify(s.Check(b, "GET", "/") == 429, "bounded client table");
                ms += 60000;
                Verify(s.Check(b, "GET", "/") == 0, "stale slot reclaimed");

                s.Ban("::ffff:" + a, TimeSpan.FromMinutes(1));
                s.Ban(b, null);
                Verify(s.Check(a, "GET", "/") == 403 && s.IsBanned(b), "active bans");
                Verify(s.Bans().Length == 2, "ban list");
                try { s.Ban("not-an-ip", null); throw new InvalidOperationException("bad IP accepted"); }
                catch (ArgumentException) { }
                try { s.Ban(a, TimeSpan.Zero); throw new InvalidOperationException("zero ban accepted"); }
                catch (ArgumentOutOfRangeException) { }
            }
            using (var s = Open())
            {
                Verify(s.Bans().Length == 2 && s.Events().Any(e => e.Contains("Permanent ban")), "restart");
                ms += 60000;
                Verify(!s.IsBanned(a) && s.Check(a, "GET", "/") == 0 && s.IsBanned(b), "expiry");
                Verify(s.Unban(b) && !s.Unban(b) && s.Bans().Length == 0, "unban");
                for (int i = 0; i < 200; i++) s.Report(a, "Invalid relay\r\nheader");
                Verify(s.Events().Count(e => e.Contains("Invalid relay")) == 1, "spam coalescing");
                Verify(!s.Events()[0].Contains('\n'), "single-line log");
                s.Report(a, "Oversized relay frame");
                Verify(s.Events()[0].Contains("Oversized relay"), "distinct incident retained");
            }
            string log = Path.Combine(folder.FullName, "security.log");
            using (var file = File.OpenWrite(log)) file.SetLength(1024 * 1024);
            using (var s = Open())
            {
                Verify(s.Bans().Length == 0, "persisted unban");
                for (int i = 0; i < 110; ++i) s.Report($"192.0.2.{i}", "Rejected relay");
                Verify(s.Events().Length == 100, "bounded history");
            }
            using (var s = Open())
            {
                Verify(File.Exists(log + ".1") && new FileInfo(log).Length < 1024 * 1024, "rotation");
                Verify(s.Events().Length == 100 && s.Events()[0].Contains("192.0.2.109"), "recent events");
            }
            File.WriteAllText(Path.Combine(folder.FullName, "bans.json"), "invalid");
            try { using var s = Open(); throw new InvalidOperationException("bad ban data accepted"); }
            catch (InvalidDataException) { }
            return "Passed | Rolling limits, concurrency, bounded memory, bans, expiry and log rotation";
        }
        finally { folder.Delete(recursive: true); }
    }
}
#endif


