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
/// Redirects are followed inside the base handler; a loopback server that answers with a redirect to
/// a remote host is the one path this does not re-check. Loopback is trusted, and a remote host can
/// only be reached that way if local code chose to redirect there.
/// </summary>
public sealed class OfflineModeHttpClientHandler : HttpClientHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        OfflineMode.ThrowIfBlocked(request.RequestUri);
        return base.SendAsync(request, cancellationToken);
    }
}
