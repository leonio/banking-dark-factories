using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Line.Workflow;

namespace Factory.Line;

// The line's view of the verifier's contract, and of the release it writes. These are the line's own records, not the
// verifier's types: the two teams share a contract (checked by its hash), not an assembly.

/// <summary>
/// A submission to the verifier.
/// </summary>
/// <param name="RunId">The run, which the verifier counts the budget against.</param>
/// <param name="Bank">The bank.</param>
/// <param name="Profile">The candidate profile, as JSON text.</param>
public sealed record SubmissionRequest(string RunId, string Bank, string Profile);

/// <summary>
/// The verifier's verdict: counts and tags.
/// </summary>
/// <param name="Status">accepted, rejected, invalid-profile, budget-exhausted, not-calibrated, and so on.</param>
/// <param name="Accepted">True only when every holdout case passed.</param>
/// <param name="SubmissionNumber">Which submission this was for the run and bank; 0 when it was not counted.</param>
/// <param name="SubmissionsLeft">How many submissions remain in the budget.</param>
/// <param name="Passed">Holdout cases passed.</param>
/// <param name="Failed">Holdout cases failed.</param>
/// <param name="FailedTags">The distinct tags of the failed cases: all the line learns about them.</param>
/// <param name="Message">One sentence for the developer.</param>
/// <param name="Problems">What is wrong with the profile itself, when it could not be used.</param>
public sealed record VerdictView(
    string Status,
    bool Accepted,
    int SubmissionNumber,
    int SubmissionsLeft,
    int Passed,
    int Failed,
    IReadOnlyList<string> FailedTags,
    string Message,
    IReadOnlyList<string> Problems)
{
    /// <summary>
    /// True when the verifier judged the candidate itself and found it wanting: its holdout cases failed, or the
    /// profile could not be used. That is worth a rework. Any other refusal (no budget left, the verifier not
    /// calibrated) is not the candidate's fault, and no rework will fix it.
    /// </summary>
    public bool CandidateRejected => Status is "rejected" or "invalid-profile";
}

/// <summary>
/// The contract extension's parameters on the verifier's agent card.
/// </summary>
/// <param name="ContractUrl">Where the contract document is served.</param>
/// <param name="Hash">The contract's hash, which must match the document's.</param>
public sealed record ContractPointer(string ContractUrl, string Hash);

/// <summary>
/// The parts of the verifier's contract document the line checks.
/// </summary>
/// <param name="Name">The agent's name.</param>
/// <param name="Owner">The team that owns it.</param>
/// <param name="Version">The contract version.</param>
/// <param name="Hash">The hash the line can pin.</param>
/// <param name="Endpoint">The A2A endpoint.</param>
public sealed record ContractView(string Name, string Owner, string Version, string Hash, string Endpoint);

/// <summary>
/// The verifier's scoreboard: calibration, submissions per bank, field results.
/// </summary>
/// <param name="Calibration">The verifier's current calibration.</param>
/// <param name="Banks">One entry per bank.</param>
public sealed record ScoreboardView(CalibrationView Calibration, IReadOnlyList<BankScoreView> Banks);

/// <summary>
/// The verifier's current calibration.
/// </summary>
/// <param name="At">When it ran.</param>
/// <param name="Fingerprint">The instruments it ran against.</param>
/// <param name="Mutants">Mutants run.</param>
/// <param name="Caught">Mutants caught.</param>
/// <param name="Score">The mutation score, 0 to 1.</param>
/// <param name="Threshold">The score needed to be calibrated.</param>
/// <param name="Calibrated">Whether the verifier is judging submissions.</param>
/// <param name="ReferencesPass">Whether every reference profile passes its holdout.</param>
/// <param name="Survivors">The mutants nobody caught: the holdout's blind spots.</param>
/// <param name="Problems">Anything that made calibration meaningless.</param>
public sealed record CalibrationView(
    DateTimeOffset At,
    string Fingerprint,
    int Mutants,
    int Caught,
    double Score,
    double Threshold,
    bool Calibrated,
    bool ReferencesPass,
    IReadOnlyList<string> Survivors,
    IReadOnlyList<string> Problems);

/// <summary>
/// One bank on the scoreboard.
/// </summary>
/// <param name="Bank">The bank.</param>
/// <param name="HoldoutCases">The size of its holdout set, never the contents.</param>
/// <param name="Submissions">Submissions received, across all runs.</param>
/// <param name="Accepted">Submissions accepted.</param>
/// <param name="Field">The latest field run, if any.</param>
public sealed record BankScoreView(string Bank, int HoldoutCases, int Submissions, int Accepted, FieldView? Field);

/// <summary>
/// A bank's latest field run.
/// </summary>
/// <param name="At">When it ran.</param>
/// <param name="ReleaseRunId">The run whose release it tested.</param>
/// <param name="Passed">Field cases passed.</param>
/// <param name="Failed">Field cases failed.</param>
/// <param name="Escapes">Every failed case, in full.</param>
public sealed record FieldView(
    DateTimeOffset At,
    string ReleaseRunId,
    int Passed,
    int Failed,
    IReadOnlyList<EscapeView> Escapes);

/// <summary>
/// One escape: a field case a released profile got wrong.
/// </summary>
/// <param name="Case">The case name.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Severity">Severe, Moderate or Minor.</param>
/// <param name="Tags">What the case exercises.</param>
/// <param name="Details">What went wrong.</param>
public sealed record EscapeView(
    string Case,
    string Outcome,
    string? Severity,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Details);

/// <summary>
/// What the release station writes next to a released profile.
/// </summary>
/// <param name="RunId">The run that produced it.</param>
/// <param name="Bank">The bank.</param>
/// <param name="AcceptedAt">When the verifier accepted it.</param>
/// <param name="ProfileHash">The product's hash.</param>
/// <param name="StationVersion">The prompts' fingerprint when it was built.</param>
/// <param name="Verdict">The verdict that accepted it.</param>
public sealed record ReleaseManifest(
    string RunId,
    string Bank,
    DateTimeOffset AcceptedAt,
    string ProfileHash,
    string StationVersion,
    VerdictView Verdict);

/// <summary>
/// <c>releases/&lt;bank&gt;/latest.json</c>: which release the field run should test.
/// </summary>
/// <param name="RunId">The run that produced the release.</param>
/// <param name="Bank">The bank.</param>
/// <param name="AcceptedAt">When the verifier accepted it.</param>
public sealed record ReleasePointer(string RunId, string Bank, DateTimeOffset AcceptedAt);

/// <summary>
/// Source-generated JSON for everything the line reads and writes. No runtime reflection.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, NewLine = "\n")]
[JsonSerializable(typeof(ImportPlan))]
[JsonSerializable(typeof(SubmissionRequest))]
[JsonSerializable(typeof(VerdictView))]
[JsonSerializable(typeof(ContractPointer))]
[JsonSerializable(typeof(ContractView))]
[JsonSerializable(typeof(ScoreboardView))]
[JsonSerializable(typeof(ReleaseManifest))]
[JsonSerializable(typeof(ReleasePointer))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class LineJson : JsonSerializerContext;
