using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Line.Workflow;

namespace Factory.Line;

// The line's view of the verifier's contract. These are the line's own records, not the verifier's types: the two
// teams share a contract (checked by its hash), not an assembly.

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
public sealed record VerdictView(
    string Status,
    bool Accepted,
    int SubmissionNumber,
    int SubmissionsLeft,
    int Passed,
    int Failed,
    IReadOnlyList<string> FailedTags,
    string Message,
    IReadOnlyList<string> Problems);

/// <summary>
/// The contract extension's parameters on the verifier's agent card.
/// </summary>
public sealed record ContractPointer(string ContractUrl, string Hash);

/// <summary>
/// The parts of the verifier's contract document the line checks.
/// </summary>
public sealed record ContractView(string Name, string Owner, string Version, string Hash, string Endpoint);

/// <summary>
/// The verifier's scoreboard: calibration, submissions per bank, field results.
/// </summary>
public sealed record ScoreboardView(CalibrationView Calibration, IReadOnlyList<BankScoreView> Banks);

/// <summary>
/// The verifier's current calibration.
/// </summary>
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
public sealed record BankScoreView(string Bank, int HoldoutCases, int Submissions, int Accepted, FieldView? Field);

/// <summary>
/// A bank's latest field run.
/// </summary>
public sealed record FieldView(DateTimeOffset At, string ReleaseRunId, int Passed, int Failed, IReadOnlyList<EscapeView> Escapes);

/// <summary>
/// One escape.
/// </summary>
public sealed record EscapeView(string Case, string Outcome, string? Severity, IReadOnlyList<string> Tags, IReadOnlyList<string> Details);

/// <summary>
/// What the release station writes next to a released profile.
/// </summary>
public sealed record ReleaseManifest(
    string RunId, string Bank, DateTimeOffset AcceptedAt, string ProfileHash, string StationVersion, VerdictView Verdict);

/// <summary>
/// <c>releases/&lt;bank&gt;/latest.json</c>: which release the field run should test.
/// </summary>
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
