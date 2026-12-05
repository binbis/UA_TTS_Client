#nullable enable

using UA_TTS_Client.Core.Enums;

namespace UA_TTS_Client.Core.Models;

/// <summary>
/// Current progress of a Reader book export (parsing pages → synthesizing fragments → writing parts).
/// </summary>
/// <param name="Stage">Export stage.</param>
/// <param name="CurrentPage">0-based index of the page batch being parsed (for Parsing).</param>
/// <param name="TotalPages">Total number of pages, or <see langword="null"/> when not known yet.</param>
/// <param name="CompletedFragments">Number of fragments already synthesized.</param>
/// <param name="SkippedFragments">Number of fragments skipped after the retries ran out.</param>
/// <param name="AverageSecondsPerFragment">Average synthesis time per fragment so far, or 0 when unknown.</param>
/// <param name="EstimatedRemainingTotalSeconds">
/// Estimated seconds left until the whole book is done (extrapolated from the
/// parsed pages), or 0 when it cannot be estimated yet.
/// </param>
/// <param name="EstimatedRemainingPartSeconds">
/// Estimated seconds left until the current part is finished, or 0 when unknown.
/// </param>
/// <param name="CurrentPart">1-based number of the part being written.</param>
/// <param name="CompletedParts">Number of parts already finished.</param>
public sealed record BookExportProgress(
    BookExportStage Stage,
    int CurrentPage,
    int? TotalPages,
    int CompletedFragments,
    int SkippedFragments,
    double AverageSecondsPerFragment,
    double EstimatedRemainingTotalSeconds,
    double EstimatedRemainingPartSeconds,
    int CurrentPart,
    int CompletedParts);
