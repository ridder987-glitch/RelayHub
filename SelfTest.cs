using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public static class SelfTest
{
    public static async Task<string> RunAsync(int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/v1/")
        };
        using var host = new ClientWebSocket();
        using var guest = new ClientWebSocket();
        host.Options.Proxy = guest.Options.Proxy = null;

        // Reserve a unique port without listening, so the direct attempt must fail
        // and cannot accidentally connect to an unrelated service.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            ExclusiveAddressUse = true
        };
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)reserved.LocalEndPoint!;
        var game = "test-" + Guid.NewGuid().ToString("N")[..20];
        string stage = "room creation";
        try
        {
            var body = JsonSerializer.Serialize(new { game, name = "Loopback test", port = endpoint.Port, protocol = "tcp" });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var created = await http.PostAsync("rooms", content, token);
            created.EnsureSuccessStatusCode();
            var room = await JsonAsync(created, token);
            var id = Required(room, "id");
            var hostToken = Required(room, "token");
            var path = "rooms/" + Uri.EscapeDataString(id) + "/";
            var relay = new Uri($"ws://127.0.0.1:{port}/v1/{path}relay");
            bool closed = false;
            try
            {
                stage = "host connection";
                host.Options.SetRequestHeader("Authorization", "Bearer " + hostToken);
                await host.ConnectAsync(relay, token);

                stage = "room discovery";
                using var listing = await http.GetAsync("rooms?game=" + game, token);
                listing.EnsureSuccessStatusCode();
                var directory = await JsonAsync(listing, token);
                if (!directory.GetProperty("rooms").EnumerateArray().Any(r => Required(r, "id") == id))
                    throw new InvalidDataException("The host was not listed for the test game.");

                stage = "guest join";
                using var join = await http.PostAsync(path + "join", null, token);
                join.EnsureSuccessStatusCode();
                var guestInfo = await JsonAsync(join, token);
                var guestToken = Required(guestInfo, "token");
                stage = "direct TCP attempt";
                await CheckFallbackAsync(guestInfo, endpoint, token);

                stage = "guest connection";
                guest.Options.SetRequestHeader("Authorization", "Bearer " + guestToken);
                await guest.ConnectAsync(relay, token);
                stage = "relay handshake";
                var ready = Encoding.UTF8.GetBytes("{\"event\":\"ready\"}");
                var hostBuffer = new byte[4097];
                var guestBuffer = new byte[4097];
                await Task.WhenAll(
                    ExpectAsync(host, hostBuffer, ready, WebSocketMessageType.Text, token),
                    ExpectAsync(guest, guestBuffer, ready, WebSocketMessageType.Text, token));

                stage = "two-way relay";
                const int rate = 15, frames = rate * 4;
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < frames; ++i)
                {
                    // Distinct payloads catch echo, stale frames, reordering and truncation.
                    byte[] a = Packet(i, 0), b = Packet(i, 1);
                    await Task.WhenAll(
                        host.SendAsync(a.AsMemory(), WebSocketMessageType.Binary, true, token).AsTask(),
                        guest.SendAsync(b.AsMemory(), WebSocketMessageType.Binary, true, token).AsTask(),
                        ExpectAsync(host, hostBuffer, b, WebSocketMessageType.Binary, token),
                        ExpectAsync(guest, guestBuffer, a, WebSocketMessageType.Binary, token));
                    var delay = TimeSpan.FromSeconds((i + 1d) / rate) - clock.Elapsed;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
                }

                // A genuine host-to-guest-to-host echo, separate from the concurrent stream.
                stage = "round trip";
                var probe = Packet(frames, 0);
                clock.Restart();
                await host.SendAsync(probe.AsMemory(), WebSocketMessageType.Binary, true, token);
                await ExpectAsync(guest, guestBuffer, probe, WebSocketMessageType.Binary, token);
                await guest.SendAsync(guestBuffer.AsMemory(0, probe.Length), WebSocketMessageType.Binary, true, token);
                await ExpectAsync(host, hostBuffer, probe, WebSocketMessageType.Binary, token);
                double ms = clock.Elapsed.TotalMilliseconds;

                stage = "host close";
                await CloseRoomAsync(http, path, hostToken, token);
                closed = true;
                return $"Passed | TCP fallback | 120 packets at 15 Hz | {ms:F1} ms round trip | Room closed";
            }
            finally
            {
                if (!closed)
                {
                    // Give cleanup its own short deadline, even when the user canceled.
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try { await CloseRoomAsync(http, path, hostToken, cleanup.Token); }
                    catch (HttpRequestException) { }
                    catch (OperationCanceledException) { }
                }
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Self-test timed out during {stage}.", ex);
        }
    }

    private static async Task CheckFallbackAsync(JsonElement info, IPEndPoint reserved, CancellationToken ct)
    {
        if (Required(info, "protocol") != "tcp" ||
            !IPAddress.TryParse(Required(info, "ip"), out var ip) ||
            !IPAddress.Loopback.Equals(ip) || !reserved.Address.Equals(ip) ||
            info.GetProperty("port").GetInt32() != reserved.Port)
            throw new InvalidDataException("Join returned an unexpected TCP endpoint. No connection attempted.");

        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
        try { await tcp.ConnectAsync(ip, reserved.Port, deadline.Token); }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.TimedOut)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return;
        }
        throw new InvalidOperationException("A non-listening test port unexpectedly accepted a connection.");
    }

    private static byte[] Packet(int sequence, int sender)
    {
        var bytes = new byte[sequence % 15 == 14 ? 4096 : 64 + sequence];
        for (int i = 0; i < bytes.Length; ++i)
            bytes[i] = unchecked((byte)(i * 31 + sequence * 7 + sender * 113));
        return bytes;
    }

    private static async Task ExpectAsync(ClientWebSocket socket, byte[] buffer, byte[] expected,
                                          WebSocketMessageType type, CancellationToken ct)
    {
        int count = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(count), ct);
            if (part.MessageType != type)
                throw new InvalidDataException($"Expected {type} but received {part.MessageType}.");
            count += part.Count;
            if (count > expected.Length) throw new InvalidDataException("Relay message too long.");
            if (part.EndOfMessage) break;
        }
        if (!buffer.AsSpan(0, count).SequenceEqual(expected))
            throw new InvalidDataException("Relay data differed from the expected message.");
    }

    private static async Task CloseRoomAsync(HttpClient http, string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path + "close");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return document.RootElement.Clone();
    }

    private static string Required(JsonElement obj, string key) =>
        obj.GetProperty(key).GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException($"Missing {key} in server response.");
}

