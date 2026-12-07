using System.Diagnostics;
using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The outcome of calibrating the verifier: do the reference profiles pass, and does the holdout catch the mutants?
/// </summary>
/// <param name="Fingerprint">The instruments this calibration was run against.</param>
/// <param name="At">When it ran (UTC).</param>
/// <param name="ReferencesPass">
/// Every bank's reference profile passes its holdout. If not, the holdout set itself is wrong.
/// </param>
/// <param name="Mutants">How many mutants were run, across all banks.</param>
/// <param name="Caught">How many the holdout caught (at least one case failed).</param>
/// <param name="Survivors">The mutants nobody caught: each one is a blind spot in a holdout set.</param>
/// <param name="Problems">Anything that stopped calibration from being meaningful.</param>
public sealed record CalibrationResult(
    string Fingerprint,
    DateTimeOffset At,
    bool ReferencesPass,
    int Mutants,
    int Caught,
    IReadOnlyList<string> Survivors,
    IReadOnlyList<string> Problems)
{
    /// <summary>
    /// The mutation score: the share of seeded faults the holdout catches.
    /// </summary>
    public double Score => Mutants == 0 ? 0 : (double)Caught / Mutants;

    /// <summary>
    /// True when the gauge can be trusted at <paramref name="threshold"/>.
    /// </summary>
    public bool IsCalibrated(double threshold) => ReferencesPass && Problems.Count == 0 && Score >= threshold;
}

/// <summary>
/// A deliberately broken copy of a reference profile.
/// </summary>
/// <param name="Bank">The bank it belongs to.</param>
/// <param name="Name">What was broken.</param>
/// <param name="Profile">The broken profile.</param>
public sealed record Mutant(string Bank, string Name, ImportProfile Profile);

/// <summary>
/// Calibrates the gauge before it measures anything: the reference must pass and its mutants must fail.
/// </summary>
/// <remarks>
/// <para>
/// This is mutation testing turned on the test set itself. A holdout that passes the reference proves its expected
/// statements are consistent with a correct profile. A holdout that fails each mutant proves it can tell a correct
/// profile from a nearly correct one. Only both together make "accepted" mean something.
/// </para>
/// <para>
/// The mutants are generated from each reference profile, one plausible mistake at a time: the kinds of mistake a
/// developer, model or person, actually makes. A mutant that survives is a blind spot, and its name says where to add
/// a case.
/// </para>
/// <para>
/// Calibration runs again whenever the instruments change, so a case the verifier team adds counts at once. Until the
/// instruments change, the last result is reused: a calibration replays every mutant against every holdout file.
/// </para>
/// </remarks>
/// <param name="instruments">The instruments.</param>
/// <param name="store">Where calibrations are recorded.</param>
/// <param name="logger">Logs each calibration where the verifier team will see it.</param>
public sealed class Calibration(Instruments instruments, VerifierStore store, ILogger<Calibration> logger)
{
    private readonly Lock _lock = new();

    /// <summary>
    /// The latest calibration, without running a new one. <see langword="null"/> until the first.
    /// </summary>
    public CalibrationResult? Latest { get; private set; }

    /// <summary>
    /// The calibration for the instruments as they are now, running it again if they changed.
    /// </summary>
    public CalibrationResult Current()
    {
        string fingerprint = instruments.Fingerprint();
        lock (_lock)
        {
            if (Latest?.Fingerprint != fingerprint)
            {
                Latest = Run(fingerprint);
                store.RecordCalibration(Latest);
                Log(Latest);
            }

            return Latest;
        }
    }

    /// <summary>
    /// The plausible mistakes, applied to a reference profile one at a time.
    /// </summary>
    /// <remarks>
    /// Each mistake applies only where it means something: there is no thousands separator to drop from a profile that
    /// has none.
    /// </remarks>
    public static IEnumerable<Mutant> MutantsOf(string bank, ImportProfile reference)
    {
        IReadOnlyList<string> swapped = [.. reference.DateFormats.Select(SwapDayAndMonth)];

        yield return new(
            bank,
            "day and month swapped",
            reference with { DateFormats = swapped });

        yield return new(
            bank,
            "lenient date order (tries the swapped format first)",
            reference with { DateFormats = [.. swapped, .. reference.DateFormats] });

        yield return new(
            bank,
            "decimal separator flipped",
            reference with
            {
                DecimalSeparator = reference.DecimalSeparator == "," ? "." : ",",
                ThousandsSeparator = reference.ThousandsSeparator switch { "." => ",", "," => ".", var other => other },
            });

        if (reference.ThousandsSeparator is { Length: > 0 })
        {
            yield return new(
                bank,
                "thousands separator dropped",
                reference with { ThousandsSeparator = null });
        }

        if (reference.Columns is { Debit: not null, Credit: not null } columns)
        {
            yield return new(
                bank,
                "money in and money out swapped",
                reference with { Columns = columns with { Debit = columns.Credit, Credit = columns.Debit } });
        }

        yield return new(
            bank,
            "bad rows skipped instead of refused",
            reference with { OnBadRow = BadRow.Skip });

        if (reference.SkipRowsStartingWith.Count > 0)
        {
            yield return new(
                bank,
                "skip rules dropped",
                reference with { SkipRowsStartingWith = [] });
        }
    }

    private CalibrationResult Run(string fingerprint)
    {
        using Activity? span = VerifierTelemetry.Source.StartActivity("calibrate");
        List<string> problems = [];
        List<string> survivors = [];
        int mutants = 0;
        int caught = 0;

        foreach (string bank in instruments.Banks())
        {
            if (instruments.Reference(bank, out IReadOnlyList<string> invalid) is not { } reference)
            {
                problems.Add($"{bank}: the reference profile is invalid: {string.Join("; ", invalid)}");
                continue;
            }

            IReadOnlyList<TestCase> holdout = instruments.Holdout(bank);
            foreach (CaseResult failed in Bench.Run(reference, holdout).Where(result => !result.Passed))
            {
                problems.Add($"{bank}: the reference fails {failed.Case.Name}: {string.Join("; ", failed.Details)}");
            }

            foreach (Mutant mutant in MutantsOf(bank, reference))
            {
                mutants++;
                if (Bench.Run(mutant.Profile, holdout).AllPassed)
                {
                    survivors.Add($"{bank}: {mutant.Name}");
                }
                else
                {
                    caught++;
                }
            }
        }

        span?.SetTag("verifier.mutants", mutants);
        span?.SetTag("verifier.caught", caught);
        return new CalibrationResult(
            fingerprint,
            DateTimeOffset.UtcNow,
            ReferencesPass: problems.Count == 0,
            mutants,
            caught,
            survivors,
            problems);
    }

    private void Log(CalibrationResult result) => logger.LogInformation(
        "Calibration {Fingerprint}: references {References}, {Caught} of {Mutants} mutants caught, score {Score:P0}, "
        + "survivors: {Survivors}",
        result.Fingerprint,
        result.ReferencesPass ? "pass" : "FAIL",
        result.Caught,
        result.Mutants,
        result.Score,
        result.Survivors.Count == 0 ? "none" : string.Join("; ", result.Survivors));

    // "dd/MM/yyyy" becomes "MM/dd/yyyy": the classic import bug, and invisible on any day after the 12th.
    private static string SwapDayAndMonth(string format) =>
        string.Create(format.Length, format, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = source[i] switch { 'd' => 'M', 'M' => 'd', var c => c };
            }
        });
}
