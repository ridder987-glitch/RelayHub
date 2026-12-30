#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class NetworkWatchTests
{
    // No sockets or real delays. The script advances a monotonic clock only
    // when the monitor itself schedules a wait. All requests hit this handler.
    private sealed class Script : HttpMessageHandler
    {
        private long now;
        internal readonly List<int> Queries = new();
        internal readonly List<int> Probes = new();
        internal readonly List<string> Log = new();
        internal readonly TaskCompletionSource Blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool RequestCanceled;
        private int Seconds => (int)(now / 1000);

        internal NetworkWatch.Inputs Inputs(string path) => new(
            () => Seconds is >= 10 and < 30 ? NetworkWatch.Level.None : NetworkWatch.Level.Internet,
            () => now,
            (delay, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (delay <= 0 || delay > 10000 || Seconds > 6000) throw new InvalidOperationException("Invalid poll timer");
                now += delay;
                return Task.FromResult(Seconds == 50);  // address-change notification
            },
            this, path);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Head && request.RequestUri?.AbsoluteUri == "https://www.microsoft.com/")
            {
                Probes.Add(Seconds);
                if (Queries.Count <= 5) return new HttpResponseMessage(HttpStatusCode.Redirect);
                throw new HttpRequestException("Simulated second endpoint failure");
            }
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != "https://api.ipify.org/")
                throw new InvalidOperationException("Unexpected network destination");

            Queries.Add(Seconds);
            switch (Queries.Count)
            {
                // Stored IP has changed since startup. Network drops after 10 s.
                case 1: case 2: return Reply("203.0.113.2");
                case 3: return Reply("203.0.113.3");
                case 4: throw new TaskCanceledException("Simulated lookup timeout");
                case >= 5 and <= 9: throw new HttpRequestException("Simulated lookup failure");
                case 10: return Reply("203.0.113.4\n");
                case 11: return Reply("127.0.0.1"); // bad response must never overwrite the last IP
                case 12:
                    Blocked.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally { RequestCanceled = ct.IsCancellationRequested; }
                    break;
            }
            throw new InvalidOperationException("Unexpected request");
        }

        private static HttpResponseMessage Reply(string text) =>
            new(HttpStatusCode.OK) { Content = new StringContent(text) };
    }

    public static async Task<string> RunAsync()
    {
        var folder = Directory.CreateTempSubdirectory("3ds-network-watch-");
        string path = Path.Combine(folder.FullName, "RelayHubData", "last-ip.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "203.0.113.1");
        var script = new Script();
        var watch = new NetworkWatch(script.Log.Add, script.Inputs(folder.FullName));
        try
        {
            var first = await Task.WhenAny(script.Blocked.Task, watch.Completion).WaitAsync(TimeSpan.FromSeconds(3));
            Check(first == script.Blocked.Task, "Worker stopped unexpectedly");
            Check(script.Queries.SequenceEqual(new[] {0, 30, 50, 950, 980, 1040, 1160, 1400, 1880, 2780, 3680, 3710}),
                "Unexpected query schedule: " + string.Join(",", script.Queries));
            Check(script.Probes.SequenceEqual(new[] {950, 980, 1040, 1160, 1400, 1880}),
                "Unexpected reachability probes");
            Check(File.ReadAllText(path) == "203.0.113.4", "Saved address stale or invalid");
            Check(script.Log.Contains("Public IP changed to 203.0.113.2") &&
                  script.Log.Contains("Public IP changed to 203.0.113.3") &&
                  script.Log.Contains("Public IP changed to 203.0.113.4"), "Missing IP change");
            Check(script.Log.Count(s => s == "Windows reports no network connection") == 1,
                "Adapter loss or duplicate reporting");
            Check(script.Log.Count(s => s == "Network restored.") == 2, "Missing recovery");
            Check(script.Log.Count(s => s == "Online. IPv4 unavailable. Retrying") == 2,
                "Repeated provider errors or invalid response");
            Check(script.Log.Count(s => s.Contains("appears unreachable")) == 1,
                "Missing or repeated Internet failure");
            Check(script.Log.IndexOf("Online. IPv4 unavailable. Retrying") <
                  script.Log.IndexOf("Checking Internet access. Retrying"), "One endpoint triggered an outage");
            Check(watch.Status == "Online. IPv4 unavailable. Retrying", "Invalid final status");
        }
        finally
        {
            watch.Dispose();
            watch.Dispose();
            await watch.Completion.WaitAsync(TimeSpan.FromSeconds(2));
            folder.Delete(recursive: true);
        }
        Check(script.RequestCanceled, "Disposal did not cancel the blocked request");
        return "Passed offline network checks, recovery, IP storage, backoff and cancellation";
    }

    private static void Check(bool pass, string reason)
    {
        if (!pass) throw new InvalidOperationException(reason);
    }
}
#endif


