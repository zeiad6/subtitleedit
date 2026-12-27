using Nikse.SubtitleEdit.Core.Common;
using System.Net.Http.Headers;
using System.Text;

namespace Nikse.SubtitleEdit.UiLogic.Http
{
    public class HttpClientDownloader : IDownloader
    {
        private readonly HttpClient _httpClient;

        public HttpClientDownloader(HttpClient httpClient) => _httpClient = httpClient;

        public Uri? BaseAddress
        {
            get => _httpClient.BaseAddress;
            set => _httpClient.BaseAddress = value;
        }

        public HttpRequestHeaders DefaultRequestHeaders => _httpClient.DefaultRequestHeaders;

        public Task<HttpResponseMessage> PostAsync(string uri, StringContent stringContent, CancellationToken cancellationToken = default)
        {
            return _httpClient.PostAsync(uri, stringContent, cancellationToken);
        }

        public async Task<string> GetStringAsync(string url)
        {
            var response = await _httpClient.GetByteArrayAsync(url).ConfigureAwait(false);
            return Encoding.UTF8.GetString(response, 0, response.Length);
        }

        public async Task DownloadAsync(string requestUri, Stream destination, IProgress<float>? progress = null, CancellationToken cancellationToken = default)
        {
            try
            {
                // The factory sets a 30-minute overall timeout for large downloads. Clearing it here
                // removed that bound for every later request on this client, so a peer that stopped
                // answering held the connection open instead of failing; the cancellation token is the
                // caller's way out, and a download that finishes is not left waiting on anything.
                _httpClient.Timeout = TimeSpan.FromMinutes(30);
                using (var response = await _httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    // A 404 or 500 body was copied to the destination and the caller saw a success:
                    // an HTML error page or a proxy notice is now a file the user believes is a model.
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException(
                            $"Download of \"{requestUri}\" failed with HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
                    }

                    var contentLength = response.Content.Headers.ContentLength;
                    using (var downloadStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (progress == null || !contentLength.HasValue)
                        {
                            await downloadStream.CopyToAsync(destination, 81920, cancellationToken).ConfigureAwait(false);
                            return;
                        }

                        // Convert absolute progress (bytes downloaded) into relative progress (0% - 100%)
                        var relativeProgress = new Progress<long>(totalBytes => progress.Report((float)totalBytes / contentLength.Value));
                        // Use extension method to report progress while downloading
                        await CopyToAsync(downloadStream, destination, 81920, relativeProgress, cancellationToken).ConfigureAwait(false);
                        progress.Report(1);
                    }
                }
            }
            catch (Exception e)
            {
                SeLogger.Error(e, $"DownloadAsync failed - {requestUri}");

                if (Environment.OSVersion.Version.Major < 10)
                {
                    SeLogger.Error("A newer OS might be needed!");
                }

                throw;
            }
        }

        public static async Task CopyToAsync(Stream source, Stream destination, int bufferSize, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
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

            // A zero-sized buffer is not an error at the door, it is a loop that spins forever without
            // reading anything; callers pass a fixed chunk size, so this only guards the public path.
            if (bufferSize == 0)
            {
                bufferSize = 81920;
            }

            var buffer = new byte[bufferSize];
            long totalBytesRead = 0;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) != 0)
            {
                await destination.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                totalBytesRead += bytesRead;
                progress?.Report(totalBytesRead);
            }
        }

        public void Dispose() => _httpClient?.Dispose();
    }
}