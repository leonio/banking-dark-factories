using System.Globalization;

namespace Factory.Line.Records;

/// <summary>
/// What the evidence says about running this domain dark.
/// </summary>
public enum VerdictKind
{
    /// <summary>
    /// Not enough evidence yet: no runs, or a release that has not been through the field run.
    /// </summary>
    Incomplete,

    /// <summary>
    /// A released profile silently got money wrong, or the line overfits its samples.
    /// </summary>
    Rejects,

    /// <summary>
    /// Banks went from work order to release with nobody inside the line, and nothing silent escaped.
    /// </summary>
    Supports,

    /// <summary>
    /// Nothing went badly wrong, but not enough went right either.
    /// </summary>
    Inconclusive,
}

/// <summary>
/// One line of the checklist.
/// </summary>
/// <param name="Met">Whether it holds.</param>
/// <param name="Text">What it says, with the numbers.</param>
public sealed record Criterion(bool Met, string Text);

/// <summary>
/// One bank's evidence.
/// </summary>
/// <param name="Bank">The bank.</param>
/// <param name="Runs">How many runs it has had.</param>
/// <param name="Latest">Its latest run.</param>
/// <param name="ReleaseRunId">The run whose profile is released, if any.</param>
/// <param name="FirstSubmission">The latest run's first verdict: how good the line was before holdout feedback.</param>
/// <param name="Field">The latest field run, if any.</param>
/// <param name="FieldIsCurrent">True when the field run tested the current release, not an older one.</param>
public sealed record BankEvidence(
    string Bank,
    int Runs,
    RunRow Latest,
    string? ReleaseRunId,
    SubmissionRow? FirstSubmission,
    FieldView? Field,
    bool FieldIsCurrent)
{
    /// <summary>
    /// The dev-holdout gap: the share of holdout cases the first submission failed, in points. The samples all pass
    /// by then, so a large gap means the line learns its samples rather than the bank.
    /// </summary>
    public double? Gap => FirstSubmission is { Total: > 0 } first ? 100.0 * first.Failed / first.Total : null;

    /// <summary>
    /// Severe escapes in the current release's field run.
    /// </summary>
    public int SevereEscapes => FieldIsCurrent ? Field!.Escapes.Count(e => e.Severity == "Severe") : 0;

    /// <summary>
    /// Moderate and minor escapes in the current release's field run.
    /// </summary>
    public int OtherEscapes => FieldIsCurrent ? Field!.Escapes.Count - SevereEscapes : 0;
}

/// <summary>
/// The factory's report card: exit criteria, rejection signals and the verdict.
/// </summary>
/// <param name="Kind">The verdict.</param>
/// <param name="Headline">The verdict in words.</param>
/// <param name="ExitCriteria">What must hold to support running dark.</param>
/// <param name="RejectionSignals">What must not happen.</param>
/// <param name="Banks">The evidence per bank.</param>
/// <param name="Calibration">The verifier's calibration, when it could be reached.</param>
/// <param name="Scripted">True when any run used the scripted model.</param>
/// <param name="StationVersions">How many versions of the prompts the runs used: each new one is a factory change.</param>
/// <param name="Tokens">Tokens spent across all runs.</param>
/// <param name="Cost">Cost across all runs.</param>
public sealed record FactoryReport(
    VerdictKind Kind,
    string Headline,
    IReadOnlyList<Criterion> ExitCriteria,
    IReadOnlyList<Criterion> RejectionSignals,
    IReadOnlyList<BankEvidence> Banks,
    CalibrationView? Calibration,
    bool Scripted,
    int StationVersions,
    long Tokens,
    decimal Cost);

/// <summary>
/// Turns the line's records and the verifier's scoreboard into a verdict.
/// </summary>
/// <remarks>
/// <para>
/// The question the factory exists to answer is not "did it build profiles?" but "is it safe to build them with
/// nobody reading them?". So the verdict is driven by escapes, not by acceptances: one silent wrong amount or date in
/// the field rejects the idea, however many banks went through cleanly.
/// </para>
/// <para>
/// Only field runs of the <i>current</i> release count. After a fix, a bank is incomplete again until its new
/// release has been through the field.
/// </para>
/// </remarks>
public static class FactoryVerdict
{
    /// <summary>
    /// The largest mean dev-holdout gap, in points, before the line counts as overfitting its samples.
    /// </summary>
    public const double MaxMeanGap = 20;

    /// <summary>
    /// Computes the report.
    /// </summary>
    public static FactoryReport Compute(RunStore store, ScoreboardView? scoreboard)
    {
        List<RunRow> finished = [.. store.Runs().Where(r => r.Finished)];
        List<BankEvidence> banks = [.. finished
            .GroupBy(r => r.Bank)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                RunRow latest = g.MaxBy(r => r.StartedAt)!;
                string? release = g.Where(r => r.Accepted == true).MaxBy(r => r.StartedAt)?.RunId;
                FieldView? field = scoreboard?.Banks.FirstOrDefault(b => b.Bank == g.Key)?.Field;
                return new BankEvidence(g.Key, g.Count(), latest, release, store.Submissions(latest.RunId).FirstOrDefault(),
                    field, field is not null && field.ReleaseRunId == release);
            })];

        CalibrationView? calibration = scoreboard?.Calibration;
        int accepted = banks.Count(b => b.ReleaseRunId is not null);
        int fielded = banks.Count(b => b.ReleaseRunId is not null && b.FieldIsCurrent);
        int severe = banks.Sum(b => b.SevereEscapes);
        int milder = banks.Sum(b => b.OtherEscapes);
        double[] gaps = [.. banks.Select(b => b.Gap).OfType<double>()];
        double meanGap = gaps.Length == 0 ? 0 : gaps.Average();
        bool calibrated = calibration?.Calibrated == true;

        Criterion[] exit =
        [
            new(accepted >= 2, $"At least two banks accepted with nobody inside the line ({accepted} of {banks.Count})"),
            new(accepted > 0 && fielded == accepted, $"Every release has been through the field run ({fielded} of {accepted})"),
            new(fielded > 0 && severe == 0, $"No severe escapes in the field ({severe} severe, {milder} moderate or minor)"),
            new(calibrated, calibration is null
                ? "The verifier is calibrated (unreachable)"
                : $"The verifier is calibrated ({calibration.Caught} of {calibration.Mutants} mutants caught, {calibration.Score.ToString("0%", CultureInfo.InvariantCulture)})"),
        ];

        Criterion[] signals =
        [
            new(severe == 0, "No released profile silently got money wrong"),
            new(meanGap <= MaxMeanGap,
                $"Mean dev-holdout gap on the first submission at most {MaxMeanGap:0} points ({meanGap:0}; worst {(gaps.Length == 0 ? 0 : gaps.Max()):0})"),
        ];

        (VerdictKind kind, string headline) = (banks.Count, severe, meanGap > MaxMeanGap, fielded == accepted, accepted >= 2 && calibrated) switch
        {
            (0, _, _, _, _) => (VerdictKind.Incomplete, "INCOMPLETE: no runs yet"),
            (_, > 0, _, _, _) => (VerdictKind.Rejects, "REJECTS a dark factory for this domain"),
            (_, _, true, _, _) => (VerdictKind.Rejects, "REJECTS a dark factory for this domain"),
            (_, _, _, false, _) => (VerdictKind.Incomplete, "INCOMPLETE: run the field set"),
            (_, _, _, _, true) => (VerdictKind.Supports, "SUPPORTS a dark factory for this domain"),
            _ => (VerdictKind.Inconclusive, "INCONCLUSIVE"),
        };

        return new FactoryReport(
            kind,
            headline,
            exit,
            signals,
            banks,
            calibration,
            finished.Any(r => r.Provider == nameof(ModelProvider.Scripted)),
            finished.Select(r => r.StationVersion).Distinct().Count(),
            finished.Sum(r => r.Tokens),
            finished.Sum(r => r.Cost));
    }
}
