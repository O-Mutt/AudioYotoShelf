namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The person cancelled the transfer: its status says Cancelled, read between steps.</summary>
public sealed class TransferCancelledException() : OperationCanceledException("Transfer was cancelled");

/// <summary>
/// The watchdog failed the run because it made no progress for too long. The job services do not
/// let Hangfire retry it: the row already says Failed with the reason, and a retry would hide that.
/// </summary>
public sealed class TransferStalledException(string reason) : Exception(reason);
