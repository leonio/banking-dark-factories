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
public sealed class FieldRun(Instruments instruments, VerifierStore store, VerifierOptions options, ILogger<FieldRun> logger)
{
    /// <summary>
    /// Runs the field set for every bank that has a release.
    /// </summary>
    /// <returns>The banks that were run.</returns>
    public IReadOnlyList<string> Run()
    {
        using Activity? run = VerifierTelemetry.Source.StartActivity("field run");
        List<string> ran = [];

        foreach (string bank in instruments.Banks())
        {
            string latest = Path.Combine(options.Releases, bank, "latest.json");
            if (!File.Exists(latest))
            {
                continue;
            }

            ReleasePointer release = JsonSerializer.Deserialize(File.ReadAllText(latest), VerifierJson.Default.ReleasePointer)!;
            string json = File.ReadAllText(Path.Combine(options.Releases, bank, release.RunId, "profile.json"));
            if (!ImportProfile.TryParse(json, out ImportProfile? profile, out IReadOnlyList<string> problems))
            {
                logger.LogError("The released profile for {Bank} ({Release}) is invalid: {Problems}", bank, release.RunId, problems);
                continue;
            }

            List<CaseResult> results = [];
            foreach (TestCase testCase in instruments.Field(bank))
            {
                using Activity? span = VerifierTelemetry.Source.StartActivity($"case field {bank}/{testCase.Name}");
                CaseResult result = Bench.RunCase(profile!, testCase);
                span?.SetTag("verifier.outcome", result.Outcome.ToString());
                span?.SetTag("verifier.severity", result.Severity?.ToString());
                results.Add(result);

                if (!result.Passed)
                {
                    VerifierTelemetry.Escapes.Add(1, new("factory.bank", bank), new("verifier.severity", result.Severity.ToString()));
                    logger.LogWarning(
                        "ESCAPE [{Severity}] {Bank} {Case} ({Tags}): {Outcome}. {Details}",
                        result.Severity, bank, testCase.Name, string.Join(", ", testCase.Tags), result.Outcome,
                        string.Join("; ", result.Details));
                }
            }

            store.RecordFieldRun(bank, release.RunId, results);
            logger.LogInformation("Field run {Bank}, release {Release}: {Passed} of {Total} passed",
                bank, release.RunId, results.PassedCount, results.Count);
            ran.Add(bank);
        }

        return ran;
    }
}
