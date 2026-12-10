using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace Nikse.SubtitleEdit.Logic.Download;

public static class DownloadHelper
{
    public static async Task DownloadFileAsync(
        HttpClient httpClient,
        string url,
        string destinationPath,
        IProgress<float>? progress,
        CancellationToken cancellationToken)
    {
        // OpenOrCreate, not Create: whatever already sits at this path is a partial a later call
        // resumes from, and truncating it before the request is even made throws that work away.
        // The stream starts at the end so the download continues where the previous one stopped.
        // A body that starts at byte zero is met by the rewind in the loop below and still
        // rewrites the file from the beginning, so the finished file is the complete one either
        // way - only the bytes on the wire differ.
        await using var fileStream = new FileStream(destinationPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 8192, true);
        if (fileStream.CanSeek)
        {
            fileStream.Seek(0, SeekOrigin.End);
        }

        await DownloadFileAsync(httpClient, url, fileStream, progress, cancellationToken,
            maxRetries: 5, timeoutSeconds: 1800, destinationPath: destinationPath);
    }

    public static async Task DownloadFileAsync(
      HttpClient httpClient,
      string url,
      Stream destination,
      IProgress<float>? progress,
      CancellationToken cancellationToken,
      int maxRetries = 5,
      int timeoutSeconds = 1800) // 30 minutes for large files
    {
        await DownloadFileAsync(
            httpClient,
            url,
            destination,
            progress,
            cancellationToken,
            maxRetries,
            timeoutSeconds,
            destinationPath: null);
    }

    /// <summary>
    /// The shared implementation. <paramref name="destinationPath"/> is the file a caller named on
    /// disk - opened by the overload above at the end of whatever partial was already there, so a
    /// later call resumes it - or null for a stream whose final destination is unknown. Only a
    /// named file can be prechecked against the volume it lives on, and a stream must never be
    /// refused on a guess. The difference shows in the rewinds: a file we opened holds a partial
    /// that a whole body from byte zero replaces, while a stream a caller positioned was placed
    /// there deliberately and keeps its prefix.
    /// </summary>
    internal static async Task DownloadFileAsync(
        HttpClient httpClient,
        string url,
        Stream destination,
        IProgress<float>? progress,
        CancellationToken cancellationToken,
        int maxRetries,
        int timeoutSeconds,
        string? destinationPath,
        IFreeSpaceProbe? freeSpaceProbe = null)
    {
        if (httpClient == null)
        {
            throw new ArgumentNullException(nameof(httpClient));
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("URL cannot be null or empty", nameof(url));
        }

        if (destination == null)
        {
            throw new ArgumentNullException(nameof(destination));
        }

        if (!destination.CanWrite)
        {
            throw new ArgumentException("Destination stream must be writable", nameof(destination));
        }

        var attempt = 0;
        Exception? lastException = null;
        long? totalBytes = null;
        var spaceChecked = false;
        var startPosition = destination.CanSeek ? destination.Position : 0;

        // The point a rewind may not go below. For a file this helper opened that is zero: the
        // bytes in it are a partial of this same download, and a body that arrives whole from
        // byte zero replaces all of them. For a stream a caller handed us it is the position the
        // caller chose - the bytes already there are theirs, and only what we appended belongs to
        // a failed attempt of ours.
        var rewindFloor = destinationPath != null ? 0 : startPosition;

        // Check if server supports range requests
        var supportsRangeRequests = await CheckRangeSupport(httpClient, url, cancellationToken);

        while (attempt < maxRetries)
        {
            attempt++;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

                var currentPosition = destination.CanSeek ? destination.Position : startPosition;

                // Create request with range header if resuming and supported
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (supportsRangeRequests && currentPosition > 0 && destination.CanSeek)
                {
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(currentPosition, null);
                }
                else if (currentPosition > rewindFloor && destination.CanSeek)
                {
                    // No Range header will be sent, so the server returns the file from
                    // byte 0 - rewind to the floor before the body arrives, otherwise the full
                    // body would be appended after the bytes already there and corrupt the
                    // download. On a resumed file the floor is zero, so the whole previous
                    // partial is discarded here; on a caller's stream only the bytes this
                    // helper itself appended are.
                    destination.Seek(rewindFloor, SeekOrigin.Begin);
                    destination.SetLength(rewindFloor);
                    currentPosition = rewindFloor;
                }

                using var response = await httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cts.Token).ConfigureAwait(false);

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                { 
                    throw new FileNotFoundException($"The requested URL was not found: {url}");
                }

                // A Range request must be answered with 206 for the range that was asked. Proxies and
                // CDNs that advertise range support but ignore the header answer 200 with the whole
                // body, which was appended after the partial bytes - silently corrupting the file
                // whenever the response was chunked and the length check below could not catch it.
                // A 206 whose Content-Range points anywhere other than the position asked for is
                // the same refusal keeping the status code: the partial is discarded and the
                // download restarts from byte zero. A 206 with no Content-Range is the ordinary
                // "here is the rest, its length is in Content-Length" answer and is honoured.
                // A stream a caller handed us keeps the original rule - the status code alone -
                // because the bytes below the entry position belong to the caller, not to a
                // partial of ours.
                var rangeFrom = response.Content.Headers.ContentRange?.From;
                var rangeHonored = response.StatusCode == System.Net.HttpStatusCode.PartialContent &&
                    (destinationPath == null || rangeFrom == null || rangeFrom.Value == currentPosition);
                if (request.Headers.Range != null &&
                    !rangeHonored &&
                    destination.CanSeek)
                {
                    destination.Seek(rewindFloor, SeekOrigin.Begin);
                    destination.SetLength(rewindFloor);
                    currentPosition = rewindFloor;
                }

                response.EnsureSuccessStatusCode();

                // Get total size from headers
                if (totalBytes == null)
                {
                    totalBytes = response.Content.Headers.ContentLength;

                    // For range requests, get total from Content-Range header
                    if (response.Content.Headers.ContentRange != null)
                    {
                        totalBytes = response.Content.Headers.ContentRange.Length;
                    }
                }

                // One bounded precheck against the volume the destination lives on, made from the
                // headers of the response that is about to be copied and therefore before the first
                // body byte is written: a disk that cannot hold the file must fail here, not at 90%
                // of a 4 GiB model. The length comes from this response's Content-Range or
                // Content-Length, which is what the download will actually send, rather than from a
                // HEAD that a proxy may answer differently; the total is latched with totalBytes, so
                // the check runs once and not on every retry, and a retry cannot conjure space that
                // was never there. An unknown length makes no demand and keeps the old behaviour. On
                // the resume path no rewind has fired and nothing has been written, so a refusal
                // leaves the partial exactly as it was for a later attempt.
                if (destinationPath != null && totalBytes is > 0 && !spaceChecked)
                {
                    DownloadSpace.EnsureSufficientSpace(destinationPath, totalBytes.Value, currentPosition, freeSpaceProbe);
                    spaceChecked = true;
                }

                var totalReadBytes = currentPosition; // Start from current position

                await using var contentStream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);

                var buffer = new byte[81920]; // 80KB buffer
                int readBytes;
                var lastProgressReport = DateTime.UtcNow;

                while ((readBytes = await contentStream.ReadAsync(buffer, cts.Token).ConfigureAwait(false)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, readBytes), cts.Token).ConfigureAwait(false);
                    totalReadBytes += readBytes;

                    // Report progress at most once per 100ms to avoid overwhelming the UI
                    if (progress != null && totalBytes > 0)
                    {
                        var now = DateTime.UtcNow;
                        if ((now - lastProgressReport).TotalMilliseconds >= 100)
                        {
                            var progressPercentage = (float)totalReadBytes / totalBytes.Value;
                            progress.Report(Math.Clamp(progressPercentage, 0f, 1f));
                            lastProgressReport = now;
                        }
                    }
                }

                // Verify download completeness if Content-Length was provided
                if (totalBytes > 0 && totalReadBytes != totalBytes.Value)
                {
                    throw new InvalidOperationException(
                        $"Download incomplete: expected {totalBytes} bytes, received {totalReadBytes} bytes");
                }

                await destination.FlushAsync(cts.Token).ConfigureAwait(false);

                // Success - report 100%
                progress?.Report(1f);
                return;
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is TaskCanceledException ||
                (ex is IOException && ex is not FileNotFoundException && ex is not InsufficientDiskSpaceException) ||
                ex is InvalidOperationException)
            {
                lastException = ex;

                // If cancellation was requested by user, don't retry - and surface it as a
                // cancellation. Falling through to the "failed after N attempts" throw below
                // meant every caller's catch (OperationCanceledException) was skipped and Cancel
                // was reported to the user as a download error.
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                // If this was the last retry, don't wait
                if (attempt >= maxRetries)
                {
                    break;
                }

                // Exponential backoff with jitter: wait before retrying
                var baseDelay = Math.Min(2000 * (int)Math.Pow(2, attempt - 1), 30000);
                var jitter = Random.Shared.Next(0, 1000);
                var delayMs = baseDelay + jitter;

                await Task.Delay(delayMs, CancellationToken.None).ConfigureAwait(false);

                // Don't reset stream position - we'll resume from where we left off
                // Only reset if we can't seek (which means we can't resume anyway)
                if (!destination.CanSeek && destination.Position > 0)
                {
                    throw new InvalidOperationException(
                        "Cannot retry download on non-seekable stream after partial download",
                        lastException);
                }
            }
        }

        // All retries exhausted
        var bytesDownloaded = destination.CanSeek ? destination.Position : 0;
        throw new InvalidOperationException(
            $"Failed to download file after {maxRetries} attempts. URL: {url}. Downloaded: {bytesDownloaded}/{totalBytes ?? 0} bytes",
            lastException);
    }

    private static async Task<bool> CheckRangeSupport(
        HttpClient httpClient,
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await httpClient.SendAsync(request, cts.Token).ConfigureAwait(false);

            return response.Headers.AcceptRanges?.Contains("bytes") == true;
        }
        catch
        {
            // If HEAD request fails, assume no range support
            return false;
        }
    }
}