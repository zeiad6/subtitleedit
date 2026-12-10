using System.Net;
using System.Net.Http;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.Settings;

namespace Nikse.SubtitleEdit.UiLogic.Http;

/// <summary>
/// Thrown when a request would leave this machine while offline mode is on. Callers may show the
/// message to the user; it names the host so the reason is not a mystery.
/// </summary>
public sealed class OfflineModeException : Exception
{
    public OfflineModeException(string message) : base(message)
    {
    }
}

/// <summary>
/// The single gate every outbound request passes through.
///
/// Offline mode is a product promise: with it on, a subtitle, an audio file or a translation never
/// leaves the machine. Loopback is exempt on purpose — Ollama, LM Studio, llama.cpp and the other
/// local model servers listen there, and blocking them would make the offline build useless. The
/// exemption is by resolved host name, not by port, because every local server picks its own port.
/// </summary>
public static class OfflineMode
{
    /// <summary>
    /// True when the user has not allowed internet access. Missing settings (a headless caller, a
    /// unit test) count as on: the safe default is that nothing is sent.
    /// </summary>
    public static bool IsEnabled
    {
        get
        {
            try
            {
                return Configuration.Settings?.General?.OfflineMode ?? true;
            }
            catch (NullReferenceException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Loopback hosts, plus the "any" addresses a local server may legitimately be reached on.
    /// </summary>
    public static bool IsLoopback(Uri? uri)
    {
        if (uri == null)
        {
            return false;
        }

        if (uri.IsLoopback)
        {
            return true;
        }

        if (!uri.IsAbsoluteUri)
        {
            return false;
        }

        // IsLoopback covers localhost, 127.0.0.0/8 and ::1. A custom hostname that resolves to
        // loopback is not detectable without a DNS lookup, and doing one here would itself be
        // network traffic, so it is treated as remote.
        //
        // 0.0.0.0 and [::] are NOT loopback: they are the "listen on every interface" bind addresses
        // a server is configured with, not addresses a client connects to. A socket opened to one of
        // them is directed at whatever the OS considers the local host, which on a machine with an
        // external interface is that interface - so exempting them would let a request for a
        // wildcard address leave the machine's own network while offline mode is on. They are
        // therefore treated as remote here, like any other non-loopback host.
        return false;
    }

    /// <summary>
    /// Throws <see cref="OfflineModeException"/> for a remote request while offline mode is on.
    /// Returns for loopback and when offline mode is off.
    /// </summary>
    public static void ThrowIfBlocked(Uri? requestUri)
    {
        if (!IsEnabled || IsLoopback(requestUri))
        {
            return;
        }

        var host = requestUri?.Host ?? "(unknown host)";
        throw new OfflineModeException(
            $"Offline mode is on, so \"{host}\" was not contacted. Turn off Options > Settings > General > Offline mode to allow internet access.");
    }
}

/// <summary>
/// <see cref="HttpClientHandler"/> with the offline gate in front of it, so every <see cref="HttpClient"/>
/// built by <see cref="HttpClientFactoryWithProxy"/> inherits the rule without each caller remembering it.
///
/// Redirects are the one way a request can end up at a host the first check never saw: the base
/// handler follows them inside the runtime, so a loopback model server that answers with a Location
/// pointing off the machine would be contacted without the gate ever looking at the destination.
/// This handler therefore follows redirects itself and checks every hop - the destination is gated,
/// and https is never allowed to become http mid-chain. Offline mode being off removes the gate,
/// not the chain: a request the user has allowed out is still followed, and the scheme rule holds
/// either way.
/// </summary>
public sealed class OfflineModeHttpClientHandler : HttpClientHandler
{
    /// <summary>
    /// How many hops a redirect chain may take before the request is abandoned. The base handler's
    /// own default is far higher; five is enough for any server that actually wants to move a
    /// request somewhere, and a chain longer than that is a loop.
    /// </summary>
    private const int MaxRedirects = 5;

    /// <summary>
    /// Requests smaller than this are buffered so a 307/308 can replay the body on the next hop,
    /// the way the base handler does when it follows redirects itself. A larger body is left alone:
    /// holding a whole upload in memory to serve a redirect that is never going to happen is the
    /// wrong trade, and a redirect that then needs the body fails loudly instead of sending half
    /// of one.
    /// </summary>
    private const long MaxBufferedRequestBody = 8 * 1024 * 1024;

    public OfflineModeHttpClientHandler()
    {
        // A HttpClientHandler locks its properties once the first request has been sent, so this
        // cannot be decided per request - and it does not need to be: following the chain here is
        // what makes the gate see every hop, whether or not offline mode is on.
        AllowAutoRedirect = false;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        OfflineMode.ThrowIfBlocked(request.RequestUri);
        return SendCheckingEveryHopAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendCheckingEveryHopAsync(HttpRequestMessage original, CancellationToken cancellationToken)
    {
        // A redirect has to be able to send the body again, and the content stream is consumed by the
        // first send. Only a body small enough to hold is made replayable (see MaxBufferedRequestBody).
        await MakeSmallBodiesReplayableAsync(original, cancellationToken).ConfigureAwait(false);

        var current = original;
        try
        {
            for (var hop = 0; ; hop++)
            {
                if (hop >= MaxRedirects)
                {
                    throw new HttpRequestException(
                        $"Too many redirects ({MaxRedirects}) for {original.RequestUri}");
                }

                OfflineMode.ThrowIfBlocked(current.RequestUri);

                var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
                var requestUri = current.RequestUri!;
                var status = response.StatusCode;
                var location = response.Headers.Location;

                if (location == null || !IsRedirectStatus(status))
                {
                    return response;
                }

                var target = location.IsAbsoluteUri ? location : new Uri(requestUri, location);

                // 307/308 promise the method and body are preserved; 301/302/303 may switch to GET.
                var keepMethodAndBody = status == HttpStatusCode.TemporaryRedirect ||
                                        status == HttpStatusCode.PermanentRedirect;
                response.Dispose();

                RedirectPolicy.EnsureFollowable(requestUri, target);
                OfflineMode.ThrowIfBlocked(target);

                var next = new HttpRequestMessage(
                    keepMethodAndBody ? current.Method : current.Method == HttpMethod.Head ? HttpMethod.Head : HttpMethod.Get,
                    target);
                CopyRequestHeaders(current, next, target);

                if (keepMethodAndBody)
                {
                    if (current.Content == null)
                    {
                        next.Content = null;
                    }
                    else if (await TryGetBufferedBodyAsync(current, out var body, cancellationToken).ConfigureAwait(false))
                    {
                        next.Content = new ByteArrayContent(body);
                        CopyContentHeaders(current.Content, next.Content);
                    }
                    else
                    {
                        throw new HttpRequestException(
                            $"A {status} redirect from {requestUri} needs the request body re-sent to {target}, and it was not buffered (larger than {MaxBufferedRequestBody} bytes).");
                    }
                }

                if (current != original)
                {
                    current.Dispose();
                }

                current = next;
            }
        }
        catch
        {
            if (current != original)
            {
                current.Dispose();
            }

            throw;
        }
    }

    private static bool IsRedirectStatus(HttpStatusCode status)
    {
        var code = (int)status;
        return code >= 300 && code <= 399;
    }

    private static bool SameOrigin(Uri left, Uri right)
    {
        return left.Scheme == right.Scheme &&
               left.Port == right.Port &&
               string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase);
    }

    private async Task MakeSmallBodiesReplayableAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var content = request.Content;
        if (content == null)
        {
            return;
        }

        var length = content.Headers.ContentLength;
        if (length.HasValue && length.Value > MaxBufferedRequestBody)
        {
            return;
        }

        // ByteArrayContent can be read as many times as a redirect chain needs; a stream content
        // cannot, so it is read once here and replaced.
        var body = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var replacement = new ByteArrayContent(body);
        CopyContentHeaders(content, replacement);
        request.Content = replacement;
    }

    private static async Task<bool> TryGetBufferedBodyAsync(HttpRequestMessage request, out byte[] body, CancellationToken cancellationToken)
    {
        if (request.Content is ByteArrayContent buffered)
        {
            body = await buffered.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        body = Array.Empty<byte>();
        return false;
    }

    private static void CopyRequestHeaders(HttpRequestMessage from, HttpRequestMessage to, Uri target)
    {
        foreach (var header in from.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                // The new url decides the Host, and the new content its own length.
                continue;
            }

            if (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) &&
                from.RequestUri != null && !SameOrigin(from.RequestUri, target))
            {
                // Credentials captured for one origin are not offered to another.
                continue;
            }

            to.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    private static void CopyContentHeaders(HttpContent from, HttpContent to)
    {
        foreach (var header in from.Headers)
        {
            to.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }
}
