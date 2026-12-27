using System.Net;

namespace Nikse.SubtitleEdit.UiLogic.Http;

/// <summary>
/// The rule that decides whether a redirect target may be contacted. Kept apart from the downloaders
/// so the rule is testable without a server: what it encodes is one comparison on the response
/// scheme, and the failure mode it prevents (an https url answered with an http Location) needs an
/// https origin to reproduce, which a unit test cannot stand up.
/// </summary>
public static class RedirectPolicy
{
    /// <summary>
    /// Throws when <paramref name="next"/> must not be contacted after <paramref name="current"/>
    /// answered with a Location header pointing at it. Only a loss of scheme is refused: an
    /// http page that redirects to https is an upgrade and is followed, and any hop that keeps the
    /// scheme is the downloader's own business.
    /// </summary>
    public static void EnsureFollowable(Uri current, Uri next)
    {
        if (current.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp)
        {
            // An https page that redirects to http hands the traffic to anyone on the path; the
            // same url must not lose its scheme mid-chain.
            throw new WebException($"Redirect from {current} to {next} downgrades https to http");
        }

        // Relative Locations resolve against the response url, so a target that is not absolute here
        // means the Location header was already malformed.
        if (!next.IsAbsoluteUri)
        {
            throw new WebException($"Redirect from {current} to {next} is not an absolute url");
        }
    }
}