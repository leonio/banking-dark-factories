using System.Globalization;

namespace Factory.Profiles;

/// <summary>
/// How a case went.
/// </summary>
public enum Outcome
{
    /// <summary>
    /// Imported exactly as expected (or refused, when refusal was expected).
    /// </summary>
    Passed,

    /// <summary>
    /// Imported, but not as expected.
    /// </summary>
    WrongStatement,

    /// <summary>
    /// Refused a file that should have been read.
    /// </summary>
    WronglyRejected,

    /// <summary>
    /// Read a file that should have been refused.
    /// </summary>
    WronglyAccepted,
}

/// <summary>
/// How bad a failure is for a bank's customer. This is what decides whether "dark" is safe.
/// </summary>
public enum Severity
{
    /// <summary>
    /// Loud: the file was refused and someone will notice. Nothing wrong was imported.
    /// </summary>
    Minor,

    /// <summary>
    /// The money is right but a description is wrong.
    /// </summary>
    Moderate,

    /// <summary>
    /// Silent wrong money: a wrong date or amount, a missing or extra transaction, or a file that should have been
    /// refused imported as if it were fine.
    /// </summary>
    Severe,
}

/// <summary>
/// The result of one case.
/// </summary>
/// <param name="Case">The case.</param>
/// <param name="Outcome">How it went.</param>
/// <param name="Severity">How bad it is, when it failed.</param>
/// <param name="Details">What differed, field by field.</param>
public sealed record CaseResult(TestCase Case, Outcome Outcome, Severity? Severity, IReadOnlyList<string> Details)
{
    /// <summary>
    /// True when the case passed.
    /// </summary>
    public bool Passed => Outcome == Outcome.Passed;
}

/// <summary>
/// Runs a profile against test cases and compares the result with what was expected.
/// </summary>
/// <remarks>
/// The one test bench both teams share: the line's dev tests and the verifier's holdout, calibration and field runs
/// all come through here, so "passed" means the same thing everywhere.
/// </remarks>
public static class Bench
{
    /// <summary>
    /// Runs every case.
    /// </summary>
    public static IReadOnlyList<CaseResult> Run(ImportProfile profile, IReadOnlyList<TestCase> cases) =>
        [.. cases.Select(testCase => RunCase(profile, testCase))];

    /// <summary>
    /// Runs one case.
    /// </summary>
    public static CaseResult RunCase(ImportProfile profile, TestCase testCase)
    {
        ImportResult actual = ProfileEngine.Import(profile, testCase.Csv);
        ExpectedImport expected = testCase.Expected;

        return (expected.Reject, actual.Rejected) switch
        {
            (true, true) => Passed(testCase),

            (true, false) => new CaseResult(
                testCase,
                Outcome.WronglyAccepted,
                Severity.Severe,
                [$"the file should have been refused, but {actual.Transactions!.Count} transactions were imported"]),

            (false, true) => new CaseResult(
                testCase,
                Outcome.WronglyRejected,
                Severity.Minor,
                [$"refused: {actual.Rejection}"]),

            (false, false) => Compare(testCase, expected.Transactions, actual.Transactions!),
        };
    }

    private static CaseResult Passed(TestCase testCase) => new(testCase, Outcome.Passed, null, []);

    // A wrong date, a wrong amount or a missing transaction is wrong money; a wrong description alone is not.
    private static CaseResult Compare(
        TestCase testCase,
        IReadOnlyList<Transaction> expected,
        IReadOnlyList<Transaction> actual)
    {
        List<string> details = [];
        bool money = false;

        if (expected.Count != actual.Count)
        {
            details.Add($"expected {expected.Count} transactions, got {actual.Count}");
            money = true;
        }

        for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            (Transaction want, Transaction got) = (expected[i], actual[i]);
            if (want.Date != got.Date)
            {
                details.Add($"transactions[{i}].date: expected {Iso(want.Date)}, got {Iso(got.Date)}");
                money = true;
            }

            if (want.Amount != got.Amount)
            {
                details.Add(
                    $"transactions[{i}].amount: expected {Invariant(want.Amount)}, got {Invariant(got.Amount)}");
                money = true;
            }

            if (want.Description != got.Description)
            {
                details.Add(
                    $"transactions[{i}].description: expected \"{want.Description}\", got \"{got.Description}\"");
            }
        }

        if (details.Count == 0)
        {
            return Passed(testCase);
        }

        Severity severity = money ? Severity.Severe : Severity.Moderate;
        return new CaseResult(testCase, Outcome.WrongStatement, severity, details);
    }

    // ISO dates in every message: "06/01/2027" is exactly the ambiguity these tests exist to catch.
    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Invariant(decimal amount) => amount.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Summaries over a set of case results, as a C# 14 extension block: members that read like properties of the list.
/// </summary>
public static class CaseResultSummaries
{
    extension(IReadOnlyList<CaseResult> results)
    {
        /// <summary>
        /// How many cases passed.
        /// </summary>
        public int PassedCount => results.Count(r => r.Passed);

        /// <summary>
        /// How many cases failed.
        /// </summary>
        public int FailedCount => results.Count(r => !r.Passed);

        /// <summary>
        /// True when every case passed (and there was at least one).
        /// </summary>
        public bool AllPassed => results.Count > 0 && results.All(r => r.Passed);

        /// <summary>
        /// The distinct tags of the failed cases, sorted: all the line is ever told about a holdout failure.
        /// </summary>
        public IReadOnlyList<string> FailedTags =>
            [.. results.Where(r => !r.Passed).SelectMany(r => r.Case.Tags).Distinct().Order(StringComparer.Ordinal)];
    }
}
