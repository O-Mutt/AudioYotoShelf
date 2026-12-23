using AudioYotoShelf.Core.Services;

namespace AudioYotoShelf.Core.Interfaces;

/// <summary>A piece of audio on disk, ready to upload as one card track.</summary>
public sealed record SplitPiece(string Path, double DurationSeconds, string Title);

/// <summary>
/// Cuts tracks over the per-track card limits into pieces. Shared by every kind of transfer so they split by
/// the same rule as the capacity projection (<see cref="ICardCapacityCalculator.ProjectedTrackCount"/>) and
/// name the pieces the same way (<see cref="TrackPieces.Title"/>).
/// </summary>
public interface ITrackSplitter
{
    /// <summary>
    /// The pieces a track spanning <paramref name="startSeconds"/> to <paramref name="endSeconds"/> of its
    /// source is cut into. A single span when it fits one track, or when its length is unknown (0), since
    /// there is nothing to divide.
    /// </summary>
    IReadOnlyList<TrackPieceSpan> Plan(double startSeconds, double endSeconds);

    /// <summary>
    /// Splits the file when the per-track limits require it, or returns it whole as the only piece. A length
    /// of 0 or less is read from the file with ffprobe first; a file whose length can't be read is returned
    /// whole. <paramref name="splitting"/> runs just before a split starts, and <paramref name="progress"/> hears
    /// from the split as it runs. The caller owns every returned file, the input included.
    /// </summary>
    Task<IReadOnlyList<SplitPiece>> SplitIfNeededAsync(
        string path, double durationSeconds, string title, Action? splitting = null, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Splits the file into exactly <paramref name="pieces"/> equal pieces at the boundaries
    /// <see cref="TrackPieces.Spans"/> gives, titled "<paramref name="title"/> - Part k of N". One piece
    /// returns the file itself. The input is left in place.
    /// </summary>
    Task<IReadOnlyList<SplitPiece>> SplitAsync(
        string path, double durationSeconds, string title, int pieces, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Splits the file at the boundaries of <paramref name="spans"/>, which are seconds from the start of this
    /// file and meet end to start, so the pieces need not be equal (a piece that was split again leaves its
    /// neighbours as they were). One span returns the file itself. The input is left in place.
    /// </summary>
    Task<IReadOnlyList<SplitPiece>> SplitAtSpansAsync(
        string path, IReadOnlyList<TrackPieceSpan> spans, string title, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Splits the file into as few equal pieces as keep each at or under <paramref name="maxPieceSeconds"/>.</summary>
    Task<IReadOnlyList<SplitPiece>> SplitByMaxDurationAsync(
        string path, double durationSeconds, string title, double maxPieceSeconds, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);
}
