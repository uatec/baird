using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services.Cast
{
    internal interface IPhonePage : ICdpPageDriver
    {
        Task<JsonElement> SendPageCommandAsync(string method, JsonObject args, CancellationToken ct);
    }

    // A private, short-lived connection to one viewer. Nothing here goes through
    // the remote's shared state, request history, logging or reconnect logic.
    internal sealed class Channel4Phone(WebSocket socket, IPhonePage browser)
    {
        internal const int Width = 400, Height = 560;

        internal static bool TrustedProxy(IPAddress address, string? origin, string? forwarded, string? expected) =>
            expected != null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            && forwarded == "https" && origin == expected;

        // A home-screen shortcut to "baird" can resolve through MagicDNS. 100.64/10
        // is also used by ISPs, so require the destination to belong to tailscale0.
        internal static bool OnTailnet(IPAddress destination)
        {
            if (destination.IsIPv4MappedToIPv6) destination = destination.MapToIPv4();
            return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == "tailscale0"
                && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(destination)));
        }

        // Direct same-origin access only when no HTTPS origin is configured.
        internal static bool LocalRemote(IPAddress address, string? origin, Uri? target, string? secureOrigin, Func<bool>? onTailnet = null)
        {
            if (secureOrigin != null || target == null || target.Scheme != "http"
                || !string.Equals(origin, target.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal) return true;
            if (address.GetAddressBytes() is [100, >= 64 and <= 127, _, _]) return onTailnet?.Invoke() == true;
            return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && CastServer.IsHomeNetwork(address);
        }

        internal static bool LoginPage(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.GetLeftPart(UriPartial.Authority) == Channel4Catalogue.SiteUrl
            && (uri.AbsolutePath == "/sign-in-or-register" || uri.AbsolutePath.StartsWith("/sign-in-or-register/", StringComparison.Ordinal)
                || uri.AbsolutePath == "/sign-in" || uri.AbsolutePath.StartsWith("/sign-in/", StringComparison.Ordinal));

        internal async Task ResizeAsync(bool enable, CancellationToken ct)
        {
            if (enable)
                await browser.SendPageCommandAsync("Emulation.setDeviceMetricsOverride", new JsonObject
                {
                    ["width"] = Width,
                    ["height"] = Height,
                    ["deviceScaleFactor"] = 1,
                    ["mobile"] = false
                }, ct);
            else await browser.SendPageCommandAsync("Emulation.clearDeviceMetricsOverride", new JsonObject(), ct);
        }

        private Task SendAsync(JsonObject message, CancellationToken ct) =>
            socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message.ToJsonString())), WebSocketMessageType.Text, true, ct);

        internal async Task FinishAsync(string status, CancellationToken ct)
        {
            if (socket.State != WebSocketState.Open) return;
            await SendAsync(new JsonObject { ["status"] = status }, ct);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", ct);
        }

        // One frame, one viewer action (or a refresh). No queued screenshots or
        // arbitrary browser commands. Check the document again after network waits.
        internal async Task<bool> ExchangeAsync(CancellationToken ct)
        {
            var info = await browser.EvaluateAsync("""
                (() => {
                  const visible = selector => Array.from(document.querySelectorAll(selector)).some(e => e.getClientRects().length && !e.disabled);
                  return { url: location.href, doc: performance.timeOrigin,
                    field: visible('input[type=password]') ? 'password' :
                      visible('input[type=email],input#email-field') ? 'email' :
                      visible('input[autocomplete=one-time-code]') ? 'code' : '' };
                })()
                """, ct);
            if (info is not { ValueKind: JsonValueKind.Object } page || !page.TryGetProperty("url", out var url)
                || !LoginPage(url.GetString() ?? "")) return true;
            var field = page.GetProperty("field").GetString();
            var shot = await browser.SendPageCommandAsync("Page.captureScreenshot",
                new JsonObject { ["format"] = "jpeg", ["quality"] = 78 }, ct);
            if (!await SameDocumentAsync(page, ct)) return true;
            await SendAsync(new JsonObject { ["image"] = shot.GetProperty("data").GetString(), ["field"] = field }, ct);

            var buffer = new byte[4096];
            int length = 0;
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(40));
                WebSocketReceiveResult part;
                do
                {
                    if (length == buffer.Length) return false;
                    part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), idle.Token);
                    if (part.MessageType != WebSocketMessageType.Text) return false;
                    length += part.Count;
                } while (!part.EndOfMessage);
                using var parsed = JsonDocument.Parse(buffer.AsMemory(0, length));
                var input = parsed.RootElement;
                var op = input.GetProperty("op").GetString();
                if (op == "refresh") return true;
                if (!await SameDocumentAsync(page, ct)) return true;
                if (op == "fill")
                {
                    var value = input.GetProperty("value").GetString();
                    if (input.GetProperty("field").GetString() != field || value is not { Length: > 0 and <= 512 }) return false;
                    var selector = field switch
                    {
                        "email" => "input[type=email],input#email-field",
                        "password" => "input[type=password]",
                        "code" => "input[autocomplete=one-time-code]",
                        _ => null
                    };
                    if (selector == null) return false;
                    // Keep the value out of evaluated scripts and exception details.
                    var focused = await browser.EvaluateAsync($$"""
                        (() => {
                          if (performance.timeOrigin !== {{page.GetProperty("doc").GetRawText()}}) return false;
                          const e = Array.from(document.querySelectorAll('{{selector}}')).find(e => e.getClientRects().length && !e.disabled);
                          if (!e) return false;
                          e.focus(); e.select(); return document.activeElement === e;
                        })()
                        """, ct);
                    if (focused is { ValueKind: JsonValueKind.True })
                        await browser.SendPageCommandAsync("Input.insertText", new JsonObject { ["text"] = value }, ct);
                    return true;
                }
                if (op == "up" || op == "down")
                {
                    await browser.SendPageCommandAsync("Input.dispatchMouseEvent", new JsonObject
                    {
                        ["type"] = "mouseWheel",
                        ["x"] = Width / 2,
                        ["y"] = Height / 2,
                        ["deltaX"] = 0,
                        ["deltaY"] = op == "down" ? 320 : -320
                    }, ct);
                    return true;
                }
                if (op != "tap") return false;
                var x = input.GetProperty("x").GetInt32();
                var y = input.GetProperty("y").GetInt32();
                if (x < 0 || y < 0 || x >= Width || y >= Height) return false;
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                    await browser.SendPageCommandAsync("Input.dispatchMouseEvent", new JsonObject
                    {
                        ["type"] = type,
                        ["x"] = x,
                        ["y"] = y,
                        ["button"] = "left",
                        ["clickCount"] = 1
                    }, ct);
                return true;
            }
            finally { Array.Clear(buffer); }
        }

        private async Task<bool> SameDocumentAsync(JsonElement page, CancellationToken ct)
        {
            var current = await browser.EvaluateAsync("({url:location.href,doc:performance.timeOrigin})", ct);
            return current is { ValueKind: JsonValueKind.Object } doc && doc.TryGetProperty("url", out var url)
                && url.GetString() == page.GetProperty("url").GetString()
                && doc.GetProperty("doc").GetDouble() == page.GetProperty("doc").GetDouble();
        }
    }
}
