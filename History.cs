using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

internal sealed record HistoryPeriod(DateOnly Start, long Rooms, long Joins, long Bytes, long UptimeSeconds,
    long Direct = 0, long Relays = 0, long Unconfirmed = 0, long Peak = 0,
    long PingSamples = 0, long PingMicros = 0, long SlowSamples = 0, bool PeakTracked = false);
internal sealed record HistorySession(DateTimeOffset Start, DateTimeOffset End, long UptimeSeconds, string Status);
internal sealed record HistoryView(HistoryPeriod[] Daily, HistoryPeriod[] Weekly, HistoryPeriod[] Monthly,
    HistorySession[] Sessions, string? Warning = null)
{
    public static HistoryView Empty { get; } = new([], [], [], []);
}

// One writer per profile. Store counts and timestamps only, never room or client details.
internal sealed class History : IDisposable
{
    private const int DaysKept = 400, SessionsKept = 64;
    // Optional fields keep the original history-v1.json readable. An old bucket
    // has an unknown peak, distinct from a measured zero on an idle server.
    private record struct Counts(long Rooms = 0, long Joins = 0, long Bytes = 0, long Milliseconds = 0,
        long Direct = 0, long Relays = 0, long Unconfirmed = 0, long Peak = 0,
        long PingSamples = 0, long PingMicros = 0, long SlowSamples = 0, bool PeakTracked = false)
    {
        public void Add(Counts other)
        {
            Rooms += other.Rooms;
            Joins += other.Joins;
            Bytes += other.Bytes;
            Milliseconds += other.Milliseconds;
            Direct += other.Direct;
            Relays += other.Relays;
            Unconfirmed += other.Unconfirmed;
            Peak = Math.Max(Peak, other.Peak);
            PeakTracked |= other.PeakTracked;
            // Add totals and denominators independently so busy days carry
            // their actual weight in the weekly and monthly averages.
            PingSamples += other.PingSamples;
            PingMicros += other.PingMicros;
            SlowSamples += other.SlowSamples;
        }
    }
    private sealed record Session(DateTimeOffset Start, DateTimeOffset End, long Duration, bool Finished);
    private sealed record Store(Dictionary<DateOnly, Counts> Days, List<Session> Sessions);

    private readonly object gate = new(), io = new();
    private readonly string file;
    private readonly TimeProvider clock;
    private Store data = new([], []);
    private FileStream? writer;
    private System.Threading.Timer? timer;
    private long started;
    private int online;
    private bool running, disposed, recovered;
    private string? warning;

    public History(string? directory = null) : this(directory, TimeProvider.System) { }
    private History(string? directory, TimeProvider clock)
    {
        this.clock = clock;
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RelayHubData");
        file = Path.Combine(directory, "history-v1.json");
    }

    private static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private void Load()
    {
        foreach (var path in new[] { file, file + ".bak" })
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 256 * 1024) throw new InvalidDataException();
                var saved = JsonSerializer.Deserialize<Store>(stream);
                if (saved?.Days == null || saved.Sessions == null || saved.Days.Count > DaysKept ||
                    saved.Sessions.Count > SessionsKept || saved.Sessions.Any(s => s == null || s.Duration < 0) ||
                    saved.Days.Values.Any(c => c.Rooms < 0 || c.Joins < 0 || c.Bytes < 0 || c.Milliseconds < 0 ||
                        c.Direct < 0 || c.Relays < 0 || c.Unconfirmed < 0 || c.Peak < 0 || c.PingMicros < 0 ||
                        c.SlowSamples < 0 || c.SlowSamples > c.PingSamples))
                    throw new InvalidDataException();
                data = saved;
                recovered = path != file;
                if (recovered) warning = "History restored from the last backup.";
                return;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                warning = "Saved history was damaged.";
            }
        }
    }

    public static HistoryView Read(string? directory = null)
    {
        var history = new History(directory);
        try { history.Load(); }
        catch (Exception ex) when (StorageError(ex)) { history.warning = "Saved history is unavailable."; }
        return history.Inspect();
    }

    public void Start()
    {
        lock (io)
        {
            if (running || disposed) return;
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    writer = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                    Load();
                }
                catch (Exception ex) when (StorageError(ex))
                {
                    writer?.Dispose();
                    writer = null;
                    warning = "History storage unavailable. This session is in memory only.";
                }
                started = clock.GetTimestamp();
                var now = clock.GetLocalNow();
                if (data.Sessions.Count >= SessionsKept) data.Sessions.RemoveAt(0);
                data.Sessions.Add(new Session(now, now, 0, false));
                running = true;
            }
            Save();
            if (writer != null)
                timer = new System.Threading.Timer(_ => Checkpoint(), null, 10000, 10000);
        }
    }

    public void RoomCreated() => Count(new Counts(1, 0, 0, 0));
    public void Joined() => Count(new Counts(0, 1, 0, 0));
    // Aggregate a second of delivered payload without a calendar conversion,
    // dictionary update and large Counts copy for every frame.
    private long bucketSecond=long.MinValue, pendingBytes;
    private DateOnly bucketDay;
    private void FlushBytes(){
        if(pendingBytes==0)return;
        Add(bucketDay,new Counts(Bytes:pendingBytes));
        pendingBytes=0;
    }
    public void Relayed(int bytes) {
        if(bytes<=0)return;
        lock(gate){
            if(!running)return;
            var now=clock.GetUtcNow();
            long second=now.ToUnixTimeSeconds();
            if(second!=bucketSecond){
                FlushBytes();
                bucketDay=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,clock.LocalTimeZone).DateTime);
                bucketSecond=second;
            }
            pendingBytes+=bytes;
        }
    }
    public void Direct() => Count(new Counts(Direct: 1));
    public void Relay() => Count(new Counts(Relays: 1));
    public void Unconfirmed() => Count(new Counts(Unconfirmed: 1));
    public void Ping(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0 || ms >= long.MaxValue / 1000d) return;
        long micros = (long)Math.Round(ms * 1000, MidpointRounding.AwayFromZero);
        Count(new Counts(PingSamples: 1, PingMicros: micros, SlowSamples: ms >= 150 ? 1 : 0));
    }
    public void Online(int playerCount)
    {
        lock (gate)
        {
            if (!running || playerCount < 0 || playerCount == online) return;
            // Account for the old population through any midnight crossed
            // since the last checkpoint, before a disconnect reduces it.
            Advance();
            online = playerCount;
            Add(DateOnly.FromDateTime(clock.GetLocalNow().DateTime), new Counts(Peak: online, PeakTracked: true));
        }
    }
    private void Count(Counts delta)
    {
        lock (gate)
        {
            if (running) Add(DateOnly.FromDateTime(clock.GetLocalNow().DateTime), delta);
        }
    }
    private void Add(DateOnly day, Counts delta)
    {
        data.Days.TryGetValue(day, out var counts);
        counts.Add(delta);
        data.Days[day] = counts;
        if (data.Days.Count > DaysKept) data.Days.Remove(data.Days.Keys.Min());
    }

    // Elapsed time comes from the monotonic clock. Split at real changes of local
    // date, including short/long days and zones whose DST transition is midnight.
    private void Advance(bool finish = false)
    {
        if (!running) return;
        FlushBytes();
        var now = clock.GetLocalNow();
        var last = data.Sessions[^1];
        long total = clock.GetElapsedTime(started).Ticks / TimeSpan.TicksPerMillisecond;
        long end = now.ToUnixTimeMilliseconds();
        long from = end - Math.Min(total - last.Duration, DaysKept * 86400000L);
        var zone = clock.LocalTimeZone;
        DateOnly Day(long ms) => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).DateTime);
        while (from < end)
        {
            var day = Day(from);
            long boundary = end;
            if (day != Day(end - 1))
            {
                long first = from + 1;
                while (first < boundary)
                {
                    long mid = first + (boundary - first) / 2;
                    if (Day(mid) == day) first = mid + 1;
                    else boundary = mid;
                }
            }
            Add(day, new Counts(Milliseconds: boundary - from, Peak: online, PeakTracked: true));
            from = boundary;
        }
        // Include the instant of startup or a sample exactly at local midnight.
        if (!finish) Add(DateOnly.FromDateTime(now.DateTime), new Counts(Peak: online, PeakTracked: true));
        data.Sessions[^1] = last with { End = now, Duration = total, Finished = finish };
    }

    private void Checkpoint()
    {
        if (!Monitor.TryEnter(io)) return;
        try { if (running) Save(); }
        finally { Monitor.Exit(io); }
    }

    // Only copy the small store while holding the counters lock. No IO on the
    // room or relay path. A failed replacement leaves the last good file intact.
    private void Save()
    {
        if (writer == null) return;
        Store copy;
        lock (gate)
        {
            Advance();
            copy = new Store(new(data.Days), new(data.Sessions));
        }
        var temp = file + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, copy);
                stream.Flush(true);
            }
            if (File.Exists(file) && !recovered) File.Replace(temp, file, file + ".bak");
            else File.Move(temp, file, true);
            recovered = false;
        }
        catch (Exception ex) when (StorageError(ex))
        {
            lock (gate) warning = "History could not be saved.";
        }
    }

    public HistoryView Inspect()
    {
        lock (gate)
        {
            Advance();
            var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var month = new DateOnly(today.Year, today.Month, 1);
            Counts[] days = new Counts[7], weeks = new Counts[8], months = new Counts[12];
            foreach (var (day, value) in data.Days)
            {
                if (day > today) continue;
                int d = today.DayNumber - day.DayNumber;
                int w = (monday.DayNumber + 6 - day.DayNumber) / 7;
                int m = (today.Year - day.Year) * 12 + today.Month - day.Month;
                if (d < days.Length) days[d].Add(value);
                if (w < weeks.Length) weeks[w].Add(value);
                if (m < months.Length) months[m].Add(value);
            }
            static HistoryPeriod Period(DateOnly start, Counts c) =>
                new(start, c.Rooms, c.Joins, c.Bytes, c.Milliseconds / 1000, c.Direct, c.Relays,
                    c.Unconfirmed, c.Peak, c.PingSamples, c.PingMicros, c.SlowSamples, c.PeakTracked);
            var recent = data.Sessions.TakeLast(10).Reverse().Select((s, i) =>
                new HistorySession(s.Start, s.End, s.Duration / 1000,
                    i == 0 && running ? "Running" : s.Finished ? "Stopped" : "Interrupted")).ToArray();
            return new HistoryView(
                days.Select((c, i) => Period(today.AddDays(-i), c)).ToArray(),
                weeks.Select((c, i) => Period(monday.AddDays(-7 * i), c)).ToArray(),
                months.Select((c, i) => Period(month.AddMonths(-i), c)).ToArray(), recent, warning);
        }
    }

    public void Dispose()
    {
        lock (io)
        {
            if (disposed) return;
            disposed = true;
            timer?.Dispose();
            lock (gate) { Advance(true); running = false; }
            try { Save(); }
            finally { writer?.Dispose(); }
        }
    }

#if DEBUG
    private sealed class TestClock(DateTimeOffset utc, TimeZoneInfo zone) : TimeProvider
    {
        public long Ticks;
        public override DateTimeOffset GetUtcNow() => utc.AddTicks(Ticks);
        public override long GetTimestamp() => Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override TimeZoneInfo LocalTimeZone => zone;
        public void Move(double seconds) => Ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    public static int Check()
    {
        static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("History check failed: " + what);
        }
        var root = Directory.CreateTempSubdirectory("3ds-history-test-");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            var time = new TestClock(new DateTimeOffset(2024, 1, 1, 4, 59, 58, TimeSpan.Zero), zone);
            string dir = root.FullName, saved = Path.Combine(dir, "history-v1.json");
            byte[] checkpoint;
            using (var h = new History(dir, time))
            {
                h.Start();
                h.RoomCreated();
                time.Move(5);
                h.Joined();
                h.Relayed(4096);
                var v = h.Inspect();
                foreach (var series in new[] { v.Daily, v.Weekly, v.Monthly })
                {
                    Require(series[0] == new HistoryPeriod(new DateOnly(2024, 1, 1), 0, 1, 4096, 3, PeakTracked: true),
                        "local day, Monday and month boundary");
                    Require(series[1].Rooms == 1 && series[1].UptimeSeconds == 2, "previous period");
                }
                Require(v.Sessions[0].Status == "Running" && v.Sessions[0].UptimeSeconds == 5, "live session");
                Require(JsonSerializer.Deserialize<HistoryView>(JsonSerializer.Serialize(v))!.Daily[0] == v.Daily[0],
                    "dashboard serialization");
                h.Checkpoint();
                checkpoint = File.ReadAllBytes(saved);
            }
            Require(Read(dir).Sessions[0].Status == "Stopped", "graceful stop");
            // Restore the last running checkpoint to simulate an abrupt process exit.
            File.WriteAllBytes(saved, checkpoint);
            time.Move(7200);
            using (var h = new History(dir, time))
            {
                h.Start();
                time.Move(4);
                var v = h.Inspect();
                Require(v.Sessions[1].Status == "Interrupted" && v.Sessions[1].UptimeSeconds == 5 &&
                    v.Daily[0].UptimeSeconds == 7 && v.Daily[0].Bytes == 4096, "restart excludes downtime");
            }
            File.WriteAllText(saved, "{");
            Require(Read(dir).Sessions.Length == 2 && Read(dir).Warning != null, "backup recovery");

            var metrics = Directory.CreateDirectory(Path.Combine(dir, "metrics")).FullName;
            File.WriteAllText(Path.Combine(metrics, "history-v1.json"),
                """{"Days":{"2024-01-01":{"Rooms":7,"Joins":5,"Bytes":2048,"Milliseconds":3000}},"Sessions":[]}""");
            var sample = new TestClock(new DateTimeOffset(2024, 1, 3, 4, 59, 58, TimeSpan.Zero), zone);
            using (var h = new History(metrics, sample))
            {
                h.Online(50);
                h.Ping(999);
                h.Start();
                h.Joined();
                var first = h.Inspect();
                Require(first.Daily[1] == new HistoryPeriod(new DateOnly(2024, 1, 1), 7, 5, 2048, 3),
                    "legacy bucket with unknown peak");
                Require(first.Daily[0].PeakTracked && first.Daily[0].Peak == 0, "reservations excluded");
                h.Direct(); h.Relay(); h.Relay(); h.Unconfirmed();
                h.Ping(10.125); h.Ping(149.875); h.Ping(150);
                h.Online(6); h.Online(4);
                h.Relayed(90);
                sample.Move(5);
                h.Relayed(10);
                h.Online(0);
                h.Direct(); h.Ping(290);
                h.Ping(double.NaN); h.Ping(double.PositiveInfinity); h.Ping(-1);
                var v = h.Inspect();
                Require(v.Daily[0].Peak == 4 && v.Daily[1].Peak == 6, "live players across midnight");
                Require(v.Daily[0].Bytes==10&&v.Daily[1].Bytes==90,"batched bytes across midnight");
                Require(v.Daily[1].PingMicros == 310000 && v.Daily[1].SlowSamples == 1, "150 ms threshold");
                foreach (var period in new[] { v.Weekly[0], v.Monthly[0] })
                    Require(period is { Direct: 2, Relays: 2, Unconfirmed: 1, Peak: 6, PeakTracked: true,
                        PingSamples: 4, PingMicros: 600000, SlowSamples: 2 } &&
                        period.PingMicros / (1000d * period.PingSamples) == 150, "weighted ping and peak rollup");
            }
            using (var h = new History(metrics, sample))
            {
                h.Start();
                var v = h.Inspect();
                Require(v.Weekly[0] is { Rooms: 7, Direct: 2, Relays: 2, Unconfirmed: 1, Peak: 6,
                    PingSamples: 4, PingMicros: 600000, SlowSamples: 2 }, "persisted connection metrics");
                h.Online(2);
                sample.Move(86397);
                Require(h.Inspect().Daily[0] is { Peak: 2, PeakTracked: true }, "exact midnight");
            }
            foreach (int hours in new[] { 23, 25 })
            {
                var midnight = hours == 23 ? new DateTimeOffset(2024, 3, 10, 5, 0, 0, TimeSpan.Zero)
                                           : new DateTimeOffset(2024, 11, 3, 4, 0, 0, TimeSpan.Zero);
                var dst = new TestClock(midnight, zone);
                using var h = new History(Path.Combine(dir, hours.ToString()), dst);
                h.Start();
                dst.Move(hours * 3600 + 1);
                var days = h.Inspect().Daily;
                Require(days[0].UptimeSeconds == 1 && days[1].UptimeSeconds == hours * 3600, "DST day");
            }
            using (var h = new History(Path.Combine(dir, "limits"), time))
            {
                h.Start();
                for (int i = 0; i < 405; i++)
                {
                    time.Move(86400);
                    h.RoomCreated();
                    h.Inspect();
                }
                System.Threading.Tasks.Parallel.For(0, 1000, _ => h.Relayed(100));
                var v = h.Inspect();
                Require(h.data.Days.Count == DaysKept && v.Daily[0].Bytes == 100000, "retention and concurrent traffic");
                Require(v.Daily.Length == 7 && v.Weekly.Length == 8 && v.Monthly.Length == 12 &&
                    JsonSerializer.SerializeToUtf8Bytes(v).Length < 8192, "bounded dashboard reply");
            }
            Console.WriteLine("PASS history, local calendar, DST, serialization, restarts, backup, retention, concurrency, legacy stats, ping and peaks");
            return 0;
        }
        finally { root.Delete(true); }
    }
#endif
}


