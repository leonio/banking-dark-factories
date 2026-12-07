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
/// <param name="StationVersions">
/// How many versions of the prompts the runs used: each new one is a factory change.
/// </param>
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
        List<RunRow> finished = [.. store.Runs().Where(run => run.Finished)];
        List<BankEvidence> banks =
        [
            .. finished
                .GroupBy(run => run.Bank)
                .OrderBy(runs => runs.Key, StringComparer.Ordinal)
                .Select(runs => Evidence(runs, store, scoreboard)),
        ];

        Measures measures = Measures.Of(banks, scoreboard?.Calibration);
        (VerdictKind kind, string headline) = Decide(measures);

        return new FactoryReport(
            kind,
            headline,
            ExitCriteria(measures),
            RejectionSignals(measures),
            banks,
            measures.Calibration,
            Scripted: finished.Any(run => run.Provider == nameof(ModelProvider.Scripted)),
            StationVersions: finished.Select(run => run.StationVersion).Distinct().Count(),
            Tokens: finished.Sum(run => run.Tokens),
            Cost: finished.Sum(run => run.Cost));
    }

    // One bank's evidence: its latest run, the run whose profile is released, and that release's field run.
    private static BankEvidence Evidence(IGrouping<string, RunRow> runs, RunStore store, ScoreboardView? scoreboard)
    {
        RunRow latest = runs.MaxBy(run => run.StartedAt)!;
        string? release = runs.Where(run => run.Accepted == true).MaxBy(run => run.StartedAt)?.RunId;
        SubmissionRow? firstSubmission = store.Submissions(latest.RunId).FirstOrDefault();
        FieldView? field = scoreboard?.Banks.FirstOrDefault(bank => bank.Bank == runs.Key)?.Field;
        bool fieldIsCurrent = field is not null && field.ReleaseRunId == release;

        return new BankEvidence(runs.Key, runs.Count(), latest, release, firstSubmission, field, fieldIsCurrent);
    }

    // Read top to bottom: what rejects the idea outright, then what is still missing, then what supports it.
    private static (VerdictKind Kind, string Headline) Decide(Measures measures)
    {
        if (measures.Banks == 0)
        {
            return (VerdictKind.Incomplete, "INCOMPLETE: no runs yet");
        }

        if (measures.SevereEscapes > 0 || measures.MeanGap > MaxMeanGap)
        {
            return (VerdictKind.Rejects, "REJECTS a dark factory for this domain");
        }

        if (measures.Fielded < measures.Accepted)
        {
            return (VerdictKind.Incomplete, "INCOMPLETE: run the field set");
        }

        if (measures.Accepted >= 2 && measures.Calibrated)
        {
            return (VerdictKind.Supports, "SUPPORTS a dark factory for this domain");
        }

        return (VerdictKind.Inconclusive, "INCONCLUSIVE");
    }

    private static Criterion[] ExitCriteria(Measures m) =>
    [
        new(m.Accepted >= 2,
            $"At least two banks accepted with nobody inside the line ({m.Accepted} of {m.Banks})"),

        new(m.Accepted > 0 && m.Fielded == m.Accepted,
            $"Every release has been through the field run ({m.Fielded} of {m.Accepted})"),

        new(m.Fielded > 0 && m.SevereEscapes == 0,
            $"No severe escapes in the field ({m.SevereEscapes} severe, {m.OtherEscapes} moderate or minor)"),

        new(m.Calibrated, m.Calibration is { } c
            ? $"The verifier is calibrated ({c.Caught} of {c.Mutants} mutants caught, {Percent(c.Score)})"
            : "The verifier is calibrated (unreachable)"),
    ];

    private static Criterion[] RejectionSignals(Measures m) =>
    [
        new(m.SevereEscapes == 0,
            "No released profile silently got money wrong"),

        new(m.MeanGap <= MaxMeanGap,
            $"Mean dev-holdout gap on the first submission at most {MaxMeanGap:0} points "
            + $"({m.MeanGap:0}; worst {m.WorstGap:0})"),
    ];

    private static string Percent(double share) => share.ToString("0%", CultureInfo.InvariantCulture);

    /// <summary>
    /// The numbers the criteria and the verdict are read from.
    /// </summary>
    private sealed record Measures(
        int Banks,
        int Accepted,
        int Fielded,
        int SevereEscapes,
        int OtherEscapes,
        double MeanGap,
        double WorstGap,
        CalibrationView? Calibration)
    {
        public bool Calibrated => Calibration?.Calibrated == true;

        public static Measures Of(IReadOnlyList<BankEvidence> banks, CalibrationView? calibration)
        {
            double[] gaps = [.. banks.Select(bank => bank.Gap).OfType<double>()];

            return new Measures(
                Banks: banks.Count,
                Accepted: banks.Count(bank => bank.ReleaseRunId is not null),
                Fielded: banks.Count(bank => bank.ReleaseRunId is not null && bank.FieldIsCurrent),
                SevereEscapes: banks.Sum(bank => bank.SevereEscapes),
                OtherEscapes: banks.Sum(bank => bank.OtherEscapes),
                MeanGap: gaps.Length == 0 ? 0 : gaps.Average(),
                WorstGap: gaps.Length == 0 ? 0 : gaps.Max(),
                calibration);
        }
    }
}
