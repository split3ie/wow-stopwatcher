namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>Result of moving an invoice PDF between the output and sent folders.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="TargetFolder">The folder the file should go to (set for <see cref="SentFileMoveOutcome.Clash"/>).</param>
/// <param name="FileName">The name of the file that clashes (set for <see cref="SentFileMoveOutcome.Clash"/>).</param>
/// <param name="NumberedName">The first free numbered name in the target folder (set for <see cref="SentFileMoveOutcome.Clash"/>).</param>
public sealed record SentFileMove(
    SentFileMoveOutcome Outcome,
    string? TargetFolder = null,
    string? FileName = null,
    string? NumberedName = null)
{
    /// <summary>No move was needed.</summary>
    public static SentFileMove None { get; } = new(SentFileMoveOutcome.NotNeeded);
}
