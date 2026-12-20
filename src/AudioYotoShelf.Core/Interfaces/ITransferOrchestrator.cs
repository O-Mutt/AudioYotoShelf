using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;

namespace AudioYotoShelf.Core.Interfaces;

/// <summary>
/// Orchestrates the full transfer pipeline from Audiobookshelf to Yoto.
/// Coordinates between ABS download, Yoto upload, icon generation, and card creation.
/// </summary>
public interface ITransferOrchestrator
{
    /// <summary>
    /// Transfer a single audiobook to a Yoto MYO card.
    /// </summary>
    Task<TransferResponse> TransferBookAsync(Guid userConnectionId, CreateTransferRequest request, Guid? transferId = null, CancellationToken ct = default);

    /// <summary>
    /// Checks a book against the card limits before it is queued, the same way the transfer job does.
    /// Returns why it can't go on one card, or null when it fits.
    /// </summary>
    Task<CapacityRefusal?> CheckBookCapacityAsync(Guid userConnectionId, string absLibraryItemId, CancellationToken ct = default);

    /// <summary>
    /// Transfer all books in a series, each to their own card or combined into one playlist.
    /// </summary>
    Task<TransferResponse[]> TransferSeriesAsync(Guid userConnectionId, CreateSeriesTransferRequest request, CancellationToken ct = default);

    /// <summary>
    /// Runs a transfer again, as the retry job does. The transfer must have been reopened first, by
    /// <see cref="PrepareRetryAsync"/> or <see cref="ResolveFailedTrackAsync"/>; a transfer still Failed
    /// or Cancelled is returned as it is, so a re-run of the job after a restart cannot undo the
    /// watchdog's Failed.
    /// </summary>
    Task<TransferResponse> RetryTransferAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Reopens a Failed or Cancelled transfer for a retry the person asked for, before the retry job
    /// is queued. False when it is neither, for example because another Retry got there first.
    /// </summary>
    Task<bool> PrepareRetryAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Carries out the person's choice for the track Yoto would not transcode and reopens the
    /// transfer, so the retry job can be queued. Tracks already on Yoto are kept.
    /// </summary>
    Task<FailedTrackOutcome> ResolveFailedTrackAsync(Guid transferId, FailedTrackAction action, CancellationToken ct = default);

    /// <summary>
    /// Cancel an in-progress transfer.
    /// </summary>
    Task CancelTransferAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Get the current status of a transfer.
    /// </summary>
    Task<TransferResponse> GetTransferStatusAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Get all transfers for a user.
    /// </summary>
    Task<TransferResponse[]> GetUserTransfersAsync(Guid userConnectionId, int page = 0, int limit = 20, CancellationToken ct = default);
}

/// <summary>A book is over the card limits, so its transfer stops before any download.</summary>
public class CardCapacityExceededException(CapacityRefusal refusal, TransferResponse? transfer = null)
    : InvalidOperationException(refusal.Message)
{
    public CapacityRefusal Refusal { get; } = refusal;

    /// <summary>
    /// The transfer as it was marked Failed, so a caller can report it without reading it back; the
    /// person may delete it in the meantime.
    /// </summary>
    public TransferResponse? Transfer { get; } = transfer;
}

public enum FailedTrackOutcome
{
    /// <summary>Done; the transfer is Pending and the retry job can be queued.</summary>
    Reopened,
    /// <summary>The transfer is not Failed on a single track, or changed while this ran.</summary>
    NoFailedTrack,
    /// <summary>The action is not offered for this track.</summary>
    NotOffered
}
