using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Nikse.SubtitleEdit.Logic.Download;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace UITests.Logic.Download;

/// <summary>
/// A download to a named file must fail before the response body is copied when the volume cannot
/// hold it, and must otherwise behave exactly as it did: an unknown Content-Length is still
/// downloaded, a resume is charged only for the bytes still owed, a refused download keeps the
/// partial for a later attempt, and a stream with no named destination is never checked at all.
/// The same file also resumes across calls, and restarts cleanly when the server cannot or will
/// not continue the partial. Every probe here is a fake - no test fills a disk.
/// </summary>
public class DownloadHelperDiskSpaceTests : IDisposable
{
    private const long Margin = DownloadSpace.SafetyMarginBytes;

    private static readonly byte[] Content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
    private const string Url = "http://127.0.0.1:9/model.bin";

    /// <summary>
    /// Answers HEAD with range support, and GET with a body described by the fixture:
    /// <paramref name="stateLength"/> false is a chunked response with no stated length,
    /// <paramref name="bodyBytes"/> cuts the body short of the total the headers declare,
    /// <paramref name="supportsRange"/> false is a server that cannot resume, and
    /// <paramref name="ignoreRange"/> / <paramref name="replyRangeFrom"/> are the two ways a server
    /// that advertises ranges refuses the one it was asked for - answering 200 with the whole body,
    /// or answering 206 while pointing its Content-Range at byte zero.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _content;
        private readonly bool _stateLength;
        private readonly bool _supportsRange;
        private readonly bool _ignoreRange;
        private readonly int? _bodyBytes;
        private readonly long? _replyRangeFrom;

        public FakeHandler(
            byte[] content,
            bool stateLength = true,
            bool supportsRange = true,
            bool ignoreRange = false,
            int? bodyBytes = null,
            long? replyRangeFrom = null)
        {
            _content = content;
            _stateLength = stateLength;
            _supportsRange = supportsRange;
            _ignoreRange = ignoreRange;
            _bodyBytes = bodyBytes;
            _replyRangeFrom = replyRangeFrom;
        }

        public int Gets { get; private set; }

        public List<string?> RangeHeaders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK);
                if (_supportsRange)
                {
                    head.Headers.Add("Accept-Ranges", "bytes");
                }

                return Task.FromResult(head);
            }

            Gets++;
            RangeHeaders.Add(request.Headers.Range?.ToString());

            // What was asked for, and what the server answers with: the range it honours, or byte
            // zero when it ignores the header, or wherever a lying Content-Range points.
            var askedFrom = 0;
            if (request.Headers.Range?.Ranges.Count > 0)
            {
                askedFrom = (int)(request.Headers.Range.Ranges.First().From ?? 0);
            }

            var answersFrom = _ignoreRange ? 0 : (_replyRangeFrom ?? askedFrom);
            var start = (int)Math.Min(answersFrom, _content.Length);
            var tail = _content[start..];
            if (_bodyBytes is > 0 && _bodyBytes.Value < tail.Length)
            {
                tail = tail[.._bodyBytes.Value];
            }

            var body = new StreamContent(new MemoryStream(tail));
            if (_stateLength)
            {
                // A 206 states the bytes it is actually sending and puts the total in Content-Range;
                // a 200 states the whole file, which is how a cut-short body still declares a total
                // it will not reach.
                body.Headers.ContentLength = answersFrom > 0 ? tail.Length : _content.Length;
            }
            else
            {
                // StreamContent otherwise volunteers its length, which would defeat this fixture.
                body.Headers.ContentLength = null;
            }

            // 206 only when a range was asked for and the server did not simply answer 200 - a
            // proxy that keeps the status code while pointing the range elsewhere still says 206.
            var isPartial = askedFrom > 0 && (!_ignoreRange || _replyRangeFrom != null);
            var response = new HttpResponseMessage(isPartial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = body,
                RequestMessage = request,
            };

            if (isPartial)
            {
                body.Headers.ContentRange = new ContentRangeHeaderValue(answersFrom, _content.Length - 1, _content.Length);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class FakeProbe : IFreeSpaceProbe
    {
        private readonly long _available;

        public FakeProbe(long available) => _available = available;

        public int Calls { get; private set; }

        public bool TryGetFreeSpace(string destinationPath, out long availableBytes)
        {
            Calls++;
            availableBytes = _available;
            return true;
        }
    }

    private sealed class ProgressRecorder : IProgress<float>
    {
        public float Last { get; private set; }

        public int Reports { get; private set; }

        public void Report(float value)
        {
            Last = value;
            Reports++;
        }
    }

    private readonly string _folder;

    public DownloadHelperDiskSpaceTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "se-download-space-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private string TempFile(string name) => Path.Combine(_folder, name);

    private static async Task<byte[]> ReadAllBytesShared(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        return bytes;
    }

    /// <summary>
    /// Opens the destination exactly as the public path overload does: at the end of whatever
    /// partial is already there. Used to drive the internal overload with a fake probe without
    /// changing what the production code path would have in its hands.
    /// </summary>
    private static FileStream OpenAsThePathOverloadDoes(string path)
    {
        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 8192, true);
        if (stream.CanSeek)
        {
            stream.Seek(0, SeekOrigin.End);
        }

        return stream;
    }

    [Fact]
    public async Task APartialFileIsResumedByTheNextCallThroughThePathOverload()
    {
        // A first attempt that is cut short mid-body leaves the bytes it managed to write behind.
        // The next call opens the same path, continues from there with a range request and
        // finishes the file: twenty bytes, once each, no duplicate prefix.
        var destination = TempFile("resumed-across-calls.bin");

        // One retry only, so the incomplete first attempt fails immediately instead of burning
        // the exponential backoff; the write path itself is the production one.
        await using (var first = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => DownloadHelper.DownloadFileAsync(
                new HttpClient(new FakeHandler(Content, bodyBytes: 7)),
                Url,
                first,
                progress: null,
                TestContext.Current.CancellationToken,
                maxRetries: 1,
                timeoutSeconds: 30,
                destinationPath: destination));
        }

        Assert.Equal(7, new FileInfo(destination).Length);

        var second = new FakeHandler(Content);
        await DownloadHelper.DownloadFileAsync(
            new HttpClient(second),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Contains("bytes=7-", second.RangeHeaders);
        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
        Assert.Equal(Content.Length, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task AServerWithoutRangeSupportTruncatesThePartialBeforeTheFirstBody()
    {
        // The server cannot continue a partial, so it will send the file from byte zero. The whole
        // body must not be appended after the seven bytes already there - that file would be
        // twenty-seven bytes long and corrupt. The partial is rewound to zero before the body
        // arrives, and the finished file is the complete one.
        var destination = TempFile("no-range-support.bin");
        await File.WriteAllBytesAsync(destination, Content[..7], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(Content, supportsRange: false);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(handler),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken);

        // No range was ever asked for, so the server's answer is the whole file from byte zero.
        Assert.Null(Assert.Single(handler.RangeHeaders));
        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
        Assert.Equal(Content.Length, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task AServerThatAdvertisesRangeButAnswers200RestartsWithoutCorruptingTheFile()
    {
        // The proxy says it serves ranges and then ignores the header: a 200 with the whole body.
        // Appending that after the seven partial bytes would produce a twenty-seven byte file, so
        // the partial is discarded and the whole body is written from byte zero.
        var destination = TempFile("range-ignored.bin");
        await File.WriteAllBytesAsync(destination, Content[..7], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(Content, ignoreRange: true);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(handler),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Contains("bytes=7-", handler.RangeHeaders);
        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
        Assert.Equal(Content.Length, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task A206ThatPointsAwayFromThePositionAskedRestartsInsteadOfCorruptingTheFile()
    {
        // The same refusal keeping the status code: the answer says 206 while its Content-Range
        // points at byte zero, so the body arrives whole. Treating that as a continuation would
        // append twenty bytes to the fifteen already there; it restarts instead.
        var destination = TempFile("range-misdirected.bin");
        await File.WriteAllBytesAsync(destination, Content[..15], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(Content, ignoreRange: true, replyRangeFrom: 0);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(handler),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Contains("bytes=15-", handler.RangeHeaders);
        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
        Assert.Equal(Content.Length, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task InsufficientSpaceThrowsBeforeTheBodyAndKeepsTheResumablePartial()
    {
        // The server would resume the seven bytes already downloaded, but the volume cannot hold
        // the thirteen still owed: the precheck refuses from the response headers. No rewind has
        // fired and no body byte has been written, so the partial is exactly what a later attempt
        // resumes from - and there is no retry, because a second attempt cannot win bytes that
        // were never there.
        var destination = TempFile("space-refused-resume.bin");
        await File.WriteAllBytesAsync(destination, Content[..7], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(Content);
        await using var stream = OpenAsThePathOverloadDoes(destination);

        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() => DownloadHelper.DownloadFileAsync(
            new HttpClient(handler),
            Url,
            stream,
            progress: null,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: destination,
            freeSpaceProbe: new FakeProbe(Content.Length - 7 + Margin - 1)));

        Assert.Contains("bytes=7-", handler.RangeHeaders);
        Assert.Equal(7, new FileInfo(destination).Length);
        Assert.Equal(1, handler.Gets);
    }

    [Fact]
    public async Task SufficientSpace_CompletesTheDownload()
    {
        var destination = TempFile("room-enough.bin");
        var progress = new ProgressRecorder();
        await using var stream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(new FakeHandler(Content)),
            Url,
            stream,
            progress,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: destination,
            freeSpaceProbe: new FakeProbe(Content.Length + Margin));
        await stream.DisposeAsync();

        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
        Assert.Equal(1f, progress.Last);
    }

    [Fact]
    public async Task UnknownLength_KeepsTheOldBehaviourEvenOnANearlyFullDisk()
    {
        // No Content-Length means no number to charge the volume for: the precheck makes no demand
        // and the download proceeds exactly as it did before, against a probe that would refuse
        // anything with a length.
        var destination = TempFile("no-length.bin");
        await using var stream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(new FakeHandler(Content, stateLength: false)),
            Url,
            stream,
            progress: null,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: destination,
            freeSpaceProbe: new FakeProbe(1));
        await stream.DisposeAsync();

        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResumeIsChargedForTheRemainingBytesOnly()
    {
        // Seven of twenty bytes are already in the file, the server answers the range with a 206
        // and the total from Content-Range, so the volume is asked for the thirteen still owed -
        // a probe with exactly that much room lets the download finish.
        var destination = TempFile("resumed.bin");
        await File.WriteAllBytesAsync(destination, Content[..7], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(Content);
        await using var stream = new FileStream(destination, FileMode.Append, FileAccess.Write, FileShare.None, 8192, true);

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(handler),
            Url,
            stream,
            progress: null,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: destination,
            freeSpaceProbe: new FakeProbe(Content.Length - 7 + Margin));
        await stream.DisposeAsync();

        Assert.Contains("bytes=7-", handler.RangeHeaders);
        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResumeRefusedBeforeWriting_WhenTheRemainingBytesDoNotFit()
    {
        // One byte less than the remainder plus the margin, with the same resume in place: the
        // check fires on the response headers and the seven bytes already downloaded are untouched.
        var destination = TempFile("resumed-too-small.bin");
        await File.WriteAllBytesAsync(destination, Content[..7], TestContext.Current.CancellationToken);
        await using var stream = new FileStream(destination, FileMode.Append, FileAccess.Write, FileShare.None, 8192, true);

        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() => DownloadHelper.DownloadFileAsync(
            new HttpClient(new FakeHandler(Content)),
            Url,
            stream,
            progress: null,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: destination,
            freeSpaceProbe: new FakeProbe(Content.Length - 7 + Margin - 1)));

        Assert.Equal(7, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task AStreamWithNoNamedDestinationIsNeverChecked()
    {
        // A caller downloading into a stream (an archive, a memory buffer, a pipe) has a final
        // destination this code cannot know: no path is named, so no volume is asked and the
        // download always proceeds.
        var probe = new FakeProbe(0);
        using var destination = new MemoryStream();

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(new FakeHandler(Content, stateLength: false)),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken,
            maxRetries: 5,
            timeoutSeconds: 30,
            destinationPath: null,
            freeSpaceProbe: probe);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(Content, destination.ToArray());
    }

    [Fact]
    public async Task ThePublicPathOverload_DownloadsOnAVolumeWithRoom()
    {
        // The public signature, the real DriveInfo probe and an ordinary temporary volume: the
        // precheck must not refuse a download that plainly fits.
        var destination = TempFile("public.bin");

        await DownloadHelper.DownloadFileAsync(
            new HttpClient(new FakeHandler(Content)),
            Url,
            destination,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(Content, await ReadAllBytesShared(destination, TestContext.Current.CancellationToken));
    }
}