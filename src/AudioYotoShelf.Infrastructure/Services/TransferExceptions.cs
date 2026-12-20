namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The person cancelled the transfer: its status says Cancelled, read between steps.</summary>
public sealed class TransferCancelledException() : OperationCanceledException("Transfer was cancelled");

/// <summary>
/// The watchdog failed the run because it made no progress for too long. The job services do not
/// let Hangfire retry it: the row already says Failed with the reason, and a retry would hide that.
/// </summary>
public sealed class TransferStalledException(string reason) : Exception(reason);

/// <summary>
/// Yoto did not transcode one of the book's tracks. The transfer is Failed with a message that names
/// the track, and the person chooses what happens to it; a Hangfire retry would upload the same track
/// and wait the same time again (#233).
/// </summary>
public sealed class TrackTranscodeFailedException(string message, Exception inner) : Exception(message, inner);
