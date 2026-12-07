using System.Diagnostics;
using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The verifier's decision: run a candidate against the hidden holdout and say how it did, in counts and tags only.
/// </summary>
/// <remarks>
/// <para>
/// Plain .NET: the <see cref="VerifierAgent"/> is only the A2A-shaped door in front of it.
/// </para>
/// <para>
/// <b>Three limits on what leaks</b>, all enforced here, on the verifier's side, so a caller cannot opt out:
/// </para>
/// <list type="number">
///   <item>Counts and tags only. No file contents, no expected values, no case names.</item>
///   <item>A submission budget per run and bank. Every rejection teaches the line a little about the holdout; the
///         budget caps how much.</item>
///   <item>Nothing is judged until calibration has passed: an uncalibrated gauge does not get to say "accepted".</item>
/// </list>
/// <para>
/// Problems with the profile itself (invalid JSON, a missing column setting) <i>are</i> returned in full: they are
/// about the candidate, not about the holdout, so sharing them leaks nothing.
/// </para>
/// </remarks>
/// <param name="instruments">The holdout sets.</param>
/// <param name="calibration">The gauge's calibration.</param>
/// <param name="store">Where submissions are recorded.</param>
/// <param name="options">The budget and threshold.</param>
public sealed class HoldoutVerifier(
    Instruments instruments,
    Calibration calibration,
    VerifierStore store,
    VerifierOptions options)
{
    // One verification at a time, so the budget check cannot race with its own record.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Verifies one submission.
    /// </summary>
    public async Task<Verdict> VerifyAsync(Submission submission, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(submission.RunId) || !Instruments.IsValidBankId(submission.Bank))
        {
            return Uncounted(
                VerdictStatus.InvalidRequest, "A submission needs a run id and a bank id such as aster-bank.");
        }

        if (!calibration.Current().IsCalibrated(options.CalibrationThreshold))
        {
            return Uncounted(
                VerdictStatus.NotCalibrated,
                "The verifier is not calibrated, so it accepts nothing. Ask the verifier team.");
        }

        IReadOnlyList<TestCase> holdout = instruments.Holdout(submission.Bank);
        if (holdout.Count == 0)
        {
            return Uncounted(VerdictStatus.UnknownBank, $"There is no holdout set for {submission.Bank}.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            int used = store.CountSubmissions(submission.RunId, submission.Bank);
            if (used >= options.SubmissionBudget)
            {
                return Uncounted(
                    VerdictStatus.BudgetExhausted,
                    $"All {options.SubmissionBudget} submissions for this run are used.");
            }

            int number = used + 1;
            int left = options.SubmissionBudget - number;

            // A span per verification, tagged with what the line is told anyway: status, counts and tags.
            using Activity? span = VerifierTelemetry.Source.StartActivity($"verify {submission.Bank}");
            span?.SetTag("factory.run_id", submission.RunId);
            span?.SetTag("factory.bank", submission.Bank);
            span?.SetTag("verifier.submission", number);

            (Verdict verdict, IReadOnlyList<CaseResult> results) = Judge(submission, holdout, number, left);

            span?.SetTag("verifier.status", verdict.Status);
            span?.SetTag("verifier.passed", verdict.Passed);
            span?.SetTag("verifier.failed", verdict.Failed);
            span?.SetTag("verifier.failed_tags", string.Join(",", verdict.FailedTags));
            span?.SetStatus(verdict.Accepted ? ActivityStatusCode.Ok : ActivityStatusCode.Error, verdict.Status);
            VerifierTelemetry.Submissions.Add(
                1, new("factory.bank", submission.Bank), new("verifier.status", verdict.Status));

            store.RecordSubmission(submission, number, verdict, results);
            return verdict;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static (Verdict Verdict, IReadOnlyList<CaseResult> Results) Judge(
        Submission submission,
        IReadOnlyList<TestCase> holdout,
        int number,
        int left)
    {
        if (!ImportProfile.TryParse(submission.Profile, out ImportProfile? profile, out IReadOnlyList<string> problems))
        {
            Verdict invalid = new(
                Status: VerdictStatus.InvalidProfile,
                Accepted: false,
                SubmissionNumber: number,
                SubmissionsLeft: left,
                Passed: 0,
                Failed: holdout.Count,
                FailedTags: [],
                Message: "The profile could not be used, so no holdout case ran.",
                Problems: problems);
            return (invalid, []);
        }

        IReadOnlyList<CaseResult> results = [.. holdout.Select(testCase => RunHoldoutCase(profile, testCase))];
        if (results.AllPassed)
        {
            Verdict accepted = new(
                Status: VerdictStatus.Accepted,
                Accepted: true,
                SubmissionNumber: number,
                SubmissionsLeft: left,
                Passed: results.Count,
                Failed: 0,
                FailedTags: [],
                Message: $"All {results.Count} holdout cases passed.",
                Problems: []);
            return (accepted, results);
        }

        Verdict rejected = new(
            Status: VerdictStatus.Rejected,
            Accepted: false,
            SubmissionNumber: number,
            SubmissionsLeft: left,
            Passed: results.PassedCount,
            Failed: results.FailedCount,
            FailedTags: results.FailedTags,
            Message: $"{results.FailedCount} of {results.Count} holdout cases failed; tags of the failed cases: "
                + $"{string.Join(", ", results.FailedTags)}. {left} submission(s) left.",
            Problems: []);
        return (rejected, results);
    }

    // A span per case, named only "case holdout" and tagged only with the case's tags. Traces are shared with the
    // factory engineer in the dashboard, and a holdout case's name is already a hint.
    private static CaseResult RunHoldoutCase(ImportProfile profile, TestCase testCase)
    {
        using Activity? span = VerifierTelemetry.Source.StartActivity("case holdout");
        span?.SetTag("verifier.case_tags", string.Join(",", testCase.Tags));
        CaseResult result = Bench.RunCase(profile, testCase);
        span?.SetTag("verifier.outcome", result.Outcome.ToString());
        return result;
    }

    // An answer that does not use up the budget: the request never reached the holdout.
    private Verdict Uncounted(string status, string message) => new(
        Status: status,
        Accepted: false,
        SubmissionNumber: 0,
        SubmissionsLeft: options.SubmissionBudget,
        Passed: 0,
        Failed: 0,
        FailedTags: [],
        Message: message,
        Problems: []);
}
