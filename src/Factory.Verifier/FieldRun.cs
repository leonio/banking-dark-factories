using System.Diagnostics;
using System.Text.Json;
using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The release station's pointer to the latest accepted profile for a bank (<c>releases/&lt;bank&gt;/latest.json</c>).
/// </summary>
/// <param name="RunId">The line run that produced the release.</param>
/// <param name="Bank">The bank.</param>
/// <param name="AcceptedAt">When the verifier accepted it.</param>
public sealed record ReleasePointer(string RunId, string Bank, DateTimeOffset AcceptedAt);

/// <summary>
/// The escape test: run each bank's released profile against field files nobody in the line has ever seen.
/// </summary>
/// <remarks>
/// <para>
/// The field set stands in for production: next month's exports, with the drift real banks produce. An accepted
/// profile that gets a field file wrong is an <b>escape</b>, and the severity of escapes is the number that decides
/// whether "dark" is safe.
/// </para>
/// <para>
/// Field results are recorded in full, case names included: a field set is used once, then retired into the holdout,
/// so knowing it afterwards leaks nothing.
/// </para>
/// </remarks>
/// <param name="instruments">The field sets.</param>
/// <param name="store">Where field runs are recorded.</param>
/// <param name="options">Where the releases are.</param>
/// <param name="logger">Logs each escape.</param>
public sealed class FieldRun(
    Instruments instruments,
    VerifierStore store,
    VerifierOptions options,
    ILogger<FieldRun> logger)
{
    /// <summary>
    /// Runs the field set for every bank that has a release.
    /// </summary>
    /// <returns>The banks that were run.</returns>
    public IReadOnlyList<string> Run()
    {
        using Activity? span = VerifierTelemetry.Source.StartActivity("field run");
        return [.. instruments.Banks().Where(RunBank)];
    }

    // Runs one bank's field set against its latest release. False when the bank has no usable release yet.
    private bool RunBank(string bank)
    {
        string latest = Path.Combine(options.Releases, bank, "latest.json");
        if (!File.Exists(latest))
        {
            return false;
        }

        ReleasePointer release = ReadPointer(latest);
        string json = File.ReadAllText(Path.Combine(options.Releases, bank, release.RunId, "profile.json"));
        if (!ImportProfile.TryParse(json, out ImportProfile? profile, out IReadOnlyList<string> problems))
        {
            logger.LogError(
                "The released profile for {Bank} ({Release}) is invalid: {Problems}", bank, release.RunId, problems);
            return false;
        }

        List<CaseResult> results = [];
        foreach (TestCase testCase in instruments.Field(bank))
        {
            CaseResult result = RunFieldCase(bank, profile, testCase);
            results.Add(result);
            if (!result.Passed)
            {
                ReportEscape(bank, result);
            }
        }

        store.RecordFieldRun(bank, release.RunId, results);
        logger.LogInformation(
            "Field run {Bank}, release {Release}: {Passed} of {Total} passed",
            bank,
            release.RunId,
            results.PassedCount,
            results.Count);
        return true;
    }

    // Field cases are named in their spans: unlike the holdout, the field set is no secret once it has been used.
    private static CaseResult RunFieldCase(string bank, ImportProfile profile, TestCase testCase)
    {
        using Activity? span = VerifierTelemetry.Source.StartActivity($"case field {bank}/{testCase.Name}");
        CaseResult result = Bench.RunCase(profile, testCase);
        span?.SetTag("verifier.outcome", result.Outcome.ToString());
        span?.SetTag("verifier.severity", result.Severity?.ToString());
        return result;
    }

    private void ReportEscape(string bank, CaseResult escape)
    {
        VerifierTelemetry.Escapes.Add(
            1, new("factory.bank", bank), new("verifier.severity", escape.Severity.ToString()));

        logger.LogWarning(
            "ESCAPE [{Severity}] {Bank} {Case} ({Tags}): {Outcome}. {Details}",
            escape.Severity,
            bank,
            escape.Case.Name,
            string.Join(", ", escape.Case.Tags),
            escape.Outcome,
            string.Join("; ", escape.Details));
    }

    private static ReleasePointer ReadPointer(string path)
    {
        using FileStream json = File.OpenRead(path);
        return JsonSerializer.Deserialize(json, VerifierJson.Default.ReleasePointer)
            ?? throw new InvalidDataException($"{path} is empty.");
    }
}
