using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;

#pragma warning disable SYSLIB0014 // this downloader intentionally uses the legacy WebRequest/WebClient stack (Settings.General.UseLegacyDownloader fallback)

namespace Nikse.SubtitleEdit.UiLogic.Http
{
    public class LegacyDownloader : IDownloader
    {
        /// <summary>
        /// Overall timeout for one request. The legacy stack asked for <see cref="Timeout.Infinite"/>,
        /// so a peer that stopped answering held the download for as long as the process lived; the
        /// value matches what <see cref="DownloaderFactory"/> gives the HttpClient downloaders.
        /// </summary>
        private static readonly int RequestTimeoutMs = (int)TimeSpan.FromMinutes(30).TotalMilliseconds;

        /// <summary>
        /// How many hops a redirect chain may take. WebRequest followed redirects on its own, which
        /// meant a host the offline gate had never looked at could be reached through a Location
        /// header; auto-redirect is off and each hop is checked instead.
        /// </summary>
        private const int MaxRedirects = 5;

        public async Task DownloadAsync(string requestUri, Stream destination, IProgress<float>? progress = null, CancellationToken cancellationToken = default)
        {
            // WebRequest does not go through HttpClient, so the handler-level gate cannot see it.
            OfflineMode.ThrowIfBlocked(Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) ? uri : null);

            var request = (HttpWebRequest)WebRequest.Create(requestUri);
            request.Timeout = RequestTimeoutMs;

            // HttpWebRequest has no cancellation token, but it does have Abort.
            using var registration = cancellationToken.Register(state => ((HttpWebRequest)state!).Abort(), request);

            var response = await SendWithRedirectValidationAsync(request, cancellationToken).ConfigureAwait(false);
            using var responseScope = response;
            var responseStream = response.GetResponseStream();

            const int bufferSize = 81920;
            var tempFileName = Path.GetTempFileName();
            try
            {
                using (var fileStream = new FileStream(tempFileName, FileMode.OpenOrCreate, FileAccess.Write))
                {
                    var buff = new byte[bufferSize];
                    int bytesRead;
                    long totalBytesRead = 0;
                    while ((bytesRead = await responseStream.ReadAsync(buff, 0, bufferSize, cancellationToken).ConfigureAwait(false)) > 0
                           && !cancellationToken.IsCancellationRequested)
                    {
                        await fileStream.WriteAsync(buff, 0, bytesRead, cancellationToken).ConfigureAwait(false);

                        totalBytesRead += bytesRead;

                        if (progress != null && response.ContentLength > 0)
                        {
                            progress.Report(totalBytesRead / (float)response.ContentLength);
                        }
                    }
                }

                using (var fs = new FileStream(tempFileName, FileMode.Open, FileAccess.Read))
                {
                    await fs.CopyToAsync(destination, 81920, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                // The partial file must not outlive a cancelled or failed download.
                try
                {
                    File.Delete(tempFileName);
                }
                catch
                {
                    // ignore
                }
            }
        }

        /// <summary>
        /// Sends the request and follows redirects itself, so every hop is checked. WebRequest would
        /// otherwise follow them inside the runtime: a host the offline gate never saw (a remote
        /// redirect off a loopback server, an https URL answered with an http Location) would be
        /// contacted without a single check.
        /// </summary>
        private static async Task<HttpWebResponse> SendWithRedirectValidationAsync(HttpWebRequest request, CancellationToken cancellationToken)
        {
            // The caller disposes the response that is finally returned.
            var current = request;

            for (var hop = 0; ; hop++)
            {
                if (hop >= MaxRedirects)
                {
                    throw new WebException($"Too many redirects ({MaxRedirects}) for {request.Address}");
                }

                current.AllowAutoRedirect = false;
                OfflineMode.ThrowIfBlocked(current.Address);

                HttpWebResponse response;
                try
                {
                    response = (HttpWebResponse)await current.GetResponseAsync().ConfigureAwait(false);
                }
                catch (WebException webException) when (webException.Response is HttpWebResponse errorResponse)
                {
                    // With auto-redirect off a 3xx arrives as an exception on some runtimes; any
                    // other error response (404, 500, a TLS failure) is not ours to swallow.
                    var errorStatus = (int)errorResponse.StatusCode;
                    if (errorStatus < 300 || errorStatus > 399)
                    {
                        throw;
                    }

                    response = errorResponse;
                }

                var status = (int)response.StatusCode;
                var location = response.Headers[HttpResponseHeader.Location];
                if (status < 300 || status > 399 || string.IsNullOrEmpty(location))
                {
                    return response;
                }

                using (response)
                {
                    if (!Uri.TryCreate(response.ResponseUri, location, out var next))
                    {
                        throw new WebException($"Malformed redirect Location \"{location}\" for {response.ResponseUri}");
                    }

                    RedirectPolicy.EnsureFollowable(response.ResponseUri, next);

                    var nextRequest = (HttpWebRequest)WebRequest.Create(next);
                    nextRequest.Method = current.Method;
                    nextRequest.Timeout = current.Timeout;
                    nextRequest.Proxy = current.Proxy;
                    current = nextRequest;
                }
            }
        }

        private readonly HttpClient _httpClient;

        public LegacyDownloader(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public Uri? BaseAddress
        {
            get => _httpClient.BaseAddress;
            set => _httpClient.BaseAddress = value;
        }

        public HttpRequestHeaders DefaultRequestHeaders => _httpClient.DefaultRequestHeaders;

        public Task<HttpResponseMessage> PostAsync(string uri, StringContent stringContent, CancellationToken cancellationToken = default)
        {
            // No TLS protocol pinning: the runtime negotiates the best mutually supported version,
            // and assigning SecurityProtocolType globally changed the default for the whole process.
            return _httpClient.PostAsync(uri, stringContent, cancellationToken);
        }

        public async Task<string> GetStringAsync(string url)
        {
            if (_httpClient.BaseAddress != null)
            {
                url = _httpClient.BaseAddress.AbsoluteUri.TrimEnd('/') + "/" + url.TrimStart('/');
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                throw new UriFormatException($"\"{url}\" is not an absolute url.");
            }

            // WebClient follows redirects without a check, so the same validated loop is used here.
            OfflineMode.ThrowIfBlocked(absolute);

            var request = (HttpWebRequest)WebRequest.Create(absolute);
            request.Timeout = RequestTimeoutMs;
            request.Proxy = GetProxy();
            foreach (var header in _httpClient.DefaultRequestHeaders)
            {
                foreach (var v in header.Value)
                {
                    request.Headers.Add(header.Key, v);
                }
            }

            using var response = await SendWithRedirectValidationAsync(request, cancellationToken: CancellationToken.None).ConfigureAwait(false);
            using var stream = response.GetResponseStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            _httpClient?.Dispose();
        }

        public static void CopyTo(Stream source, Stream destination, int bufferSize)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (bufferSize < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bufferSize));
            }

            var buffer = new byte[bufferSize];
            var bytesRead = int.MaxValue;
            while (bytesRead != 0)
            {
                if (bytesRead != int.MaxValue)
                {
                    destination.Write(buffer, 0, bytesRead);
                }

                bytesRead = source.Read(buffer, 0, buffer.Length);
            }
        }

        public static IWebProxy? GetProxy()
        {
            var proxySettings = Configuration.Settings.Proxy;
            if (string.IsNullOrEmpty(proxySettings.ProxyAddress))
            {
                return null;
            }

            var proxy = new WebProxy(proxySettings.ProxyAddress);
            if (!proxySettings.UseDefaultCredentials && !string.IsNullOrEmpty(proxySettings.UserName))
            {
                proxy.Credentials = string.IsNullOrEmpty(proxySettings.Domain)
                    ? new NetworkCredential(proxySettings.UserName, proxySettings.DecodePassword())
                    : new NetworkCredential(proxySettings.UserName, proxySettings.DecodePassword(), proxySettings.Domain);
            }
            else
            {
                proxy.UseDefaultCredentials = true;
            }

            return new BypassingWebProxy(proxy, proxySettings.BypassList);
        }
    }
}