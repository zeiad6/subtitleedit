namespace SeConv.Core;

/// <summary>
/// Ctrl+C for a conversion run. The first Ctrl+C asks the run to stop at the next safe point
/// (between files, tracks, OCR images or translation batches) so nothing half-written replaces an
/// existing output and the summary/--json result still lists what was done; a second Ctrl+C
/// ends the process at once, like before.
/// </summary>
internal static class CliCancellation
{
    /// <summary>The conventional exit code of a command stopped by Ctrl+C (128 + SIGINT).</summary>
    public const int ExitCode = 130;

    private static CancellationTokenSource _source = new();

    public static CancellationToken Token => _source.Token;

    public static bool IsCancellationRequested => _source.IsCancellationRequested;

    public static void ThrowIfCancellationRequested() => _source.Token.ThrowIfCancellationRequested();

    /// <summary>
    /// Listens for Ctrl+C until disposed. Only the convert command does this: the other commands
    /// are short and keep the default "Ctrl+C ends the process".
    /// </summary>
    public static IDisposable Listen()
    {
        _source = new CancellationTokenSource();

        void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            if (_source.IsCancellationRequested)
            {
                // Second Ctrl+C: let the runtime end the process now, without leaving the temp
                // file of an output being written behind (the old output stays as it was).
                AtomicFileWriter.DeleteActiveTempFiles();
                return;
            }

            e.Cancel = true;
            Console.Error.WriteLine("Cancelling... (press Ctrl+C again to stop at once)");
            _source.Cancel();
        }

        Console.CancelKeyPress += OnCancelKeyPress;
        return new Subscription(() => Console.CancelKeyPress -= OnCancelKeyPress);
    }

    /// <summary>
    /// Links a token handed to a command by its caller into this run's source, so a host that
    /// runs a command in-process (Spectre's <c>CommandApp.Run(args, token)</c> forwards the
    /// token to <c>ExecuteAsync</c>) cancels exactly like Ctrl+C does: the same flags the
    /// converter polls, the same "stop between files" points, the same exit code. The convert
    /// command accepted the parameter and ignored it, which left an embedded host with no way
    /// to stop a run.
    /// <para>
    /// A no-op for a token that can never cancel, and for the CLI path where the token already
    /// is <see cref="Token"/> - the second Ctrl+C stays the only force-delete path, because a
    /// host cancel takes the same graceful stop (the first Ctrl+C), never the kill one.
    /// </para>
    /// </summary>
    public static IDisposable LinkHostToken(CancellationToken hostToken)
    {
        if (!hostToken.CanBeCanceled || hostToken == Token)
        {
            return NoOp;
        }

        // Cancel the source the run polls, not this method's caller: every CliCancellation
        // consumer (the converter's ThrowIfCancellationRequested, its catch filters, the
        // translate runner) keeps working unchanged. An already-cancelled token fires the
        // callback synchronously here, which is what stops a run before its first file.
        var registration = hostToken.Register(static () => CancelRunSource());

        return new Subscription(() => registration.Dispose());
    }

    /// <summary>
    /// Reads the current source at fire time, so a <c>Listen</c> that re-armed in between
    /// still cancels the source the run actually polls.
    /// </summary>
    private static void CancelRunSource()
    {
        try
        {
            _source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A replaced source is already gone; the run polls the new one.
        }
    }

    private static readonly IDisposable NoOp = new Subscription(static () => { });

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
