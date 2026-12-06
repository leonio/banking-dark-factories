using System.Globalization;
using System.Text.Json;
using Factory.Profiles;
using Microsoft.Data.Sqlite;

namespace Factory.Verifier;

/// <summary>
/// The verifier's own records, in its own SQLite file.
/// </summary>
/// <remarks>
/// <para>
/// Per-case holdout results live here and nowhere else: the line cannot read this file, and the scoreboard only
/// publishes aggregates.
/// </para>
/// <para>
/// SQLite because it is one portable file that works the same on macOS, Windows and Linux, needs no server, and lives
/// happily in a Docker volume. Plain SQL keeps the schema visible; there are five small tables and nothing an ORM
/// would add. A connection per call is cheap for SQLite (connections are pooled).
/// </para>
/// </remarks>
public sealed class VerifierStore
{
    private readonly string _connectionString;

    /// <summary>
    /// Opens (and if needed creates) <c>verifier.db</c> in the configured data folder.
    /// </summary>
    public VerifierStore(VerifierOptions options)
    {
        Directory.CreateDirectory(options.Data);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(options.Data, "verifier.db") }.ToString();

        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS calibrations (
                at TEXT NOT NULL, fingerprint TEXT NOT NULL, mutants INTEGER NOT NULL, caught INTEGER NOT NULL,
                score REAL NOT NULL, references_pass INTEGER NOT NULL, survivors TEXT NOT NULL, problems TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS submissions (
                id INTEGER PRIMARY KEY, at TEXT NOT NULL, run_id TEXT NOT NULL, bank TEXT NOT NULL, number INTEGER NOT NULL,
                status TEXT NOT NULL, passed INTEGER NOT NULL, failed INTEGER NOT NULL, failed_tags TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS submission_cases (
                submission_id INTEGER NOT NULL, case_name TEXT NOT NULL, outcome TEXT NOT NULL, severity TEXT,
                details TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS field_runs (
                id INTEGER PRIMARY KEY, at TEXT NOT NULL, bank TEXT NOT NULL, release_run_id TEXT NOT NULL,
                passed INTEGER NOT NULL, failed INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS field_cases (
                field_run_id INTEGER NOT NULL, case_name TEXT NOT NULL, outcome TEXT NOT NULL, severity TEXT,
                tags TEXT NOT NULL, details TEXT NOT NULL);
            """);
    }

    /// <summary>
    /// Records a calibration.
    /// </summary>
    public void RecordCalibration(CalibrationResult result) => Execute(
        "INSERT INTO calibrations VALUES ($at, $fingerprint, $mutants, $caught, $score, $pass, $survivors, $problems)",
        ("$at", Iso(result.At)),
        ("$fingerprint", result.Fingerprint),
        ("$mutants", result.Mutants),
        ("$caught", result.Caught),
        ("$score", result.Score),
        ("$pass", result.ReferencesPass),
        ("$survivors", Json(result.Survivors)),
        ("$problems", Json(result.Problems)));

    /// <summary>
    /// How many submissions a run has made for a bank. The budget is enforced here, on the verifier's side.
    /// </summary>
    public int CountSubmissions(string runId, string bank) => (int)ScalarInt64(
        "SELECT COUNT(*) FROM submissions WHERE run_id = $run AND bank = $bank", ("$run", runId), ("$bank", bank));

    /// <summary>
    /// Records a submission and, for the verifier team only, its per-case results.
    /// </summary>
    public void RecordSubmission(Submission submission, int number, Verdict verdict, IReadOnlyList<CaseResult> cases)
    {
        long id = ScalarInt64(
            """
            INSERT INTO submissions (at, run_id, bank, number, status, passed, failed, failed_tags)
            VALUES ($at, $run, $bank, $number, $status, $passed, $failed, $tags) RETURNING id
            """,
            ("$at", Iso(DateTimeOffset.UtcNow)),
            ("$run", submission.RunId),
            ("$bank", submission.Bank),
            ("$number", number),
            ("$status", verdict.Status),
            ("$passed", verdict.Passed),
            ("$failed", verdict.Failed),
            ("$tags", Json(verdict.FailedTags)));

        foreach (CaseResult result in cases)
        {
            Execute(
                "INSERT INTO submission_cases VALUES ($id, $case, $outcome, $severity, $details)",
                ("$id", id),
                ("$case", result.Case.Name),
                ("$outcome", result.Outcome.ToString()),
                ("$severity", result.Severity?.ToString()),
                ("$details", Json(result.Details)));
        }
    }

    /// <summary>
    /// Records a field run: the one-off test of a released profile against files nobody in the line has seen.
    /// </summary>
    public void RecordFieldRun(string bank, string releaseRunId, IReadOnlyList<CaseResult> cases)
    {
        long id = ScalarInt64(
            """
            INSERT INTO field_runs (at, bank, release_run_id, passed, failed)
            VALUES ($at, $bank, $release, $passed, $failed) RETURNING id
            """,
            ("$at", Iso(DateTimeOffset.UtcNow)),
            ("$bank", bank),
            ("$release", releaseRunId),
            ("$passed", cases.PassedCount),
            ("$failed", cases.FailedCount));

        foreach (CaseResult result in cases)
        {
            Execute(
                "INSERT INTO field_cases VALUES ($id, $case, $outcome, $severity, $tags, $details)",
                ("$id", id),
                ("$case", result.Case.Name),
                ("$outcome", result.Outcome.ToString()),
                ("$severity", result.Severity?.ToString()),
                ("$tags", Json(result.Case.Tags)),
                ("$details", Json(result.Details)));
        }
    }

    /// <summary>
    /// What the factory engineer may see: calibration, submissions per bank, and field results in full.
    /// </summary>
    public Scoreboard Scoreboard(Instruments instruments, CalibrationResult calibration, double threshold)
    {
        using SqliteConnection connection = Open();
        List<BankScore> banks = [];
        foreach (string bank in instruments.Banks())
        {
            int submissions = (int)ScalarInt64("SELECT COUNT(*) FROM submissions WHERE bank = $bank", ("$bank", bank));
            int accepted = (int)ScalarInt64("SELECT COUNT(*) FROM submissions WHERE bank = $bank AND status = 'accepted'", ("$bank", bank));
            banks.Add(new BankScore(bank, instruments.Holdout(bank).Count, submissions, accepted, LatestField(connection, bank)));
        }

        return new Scoreboard(
            new CalibrationSummary(
                calibration.At,
                calibration.Fingerprint,
                calibration.Mutants,
                calibration.Caught,
                calibration.Score,
                threshold,
                calibration.IsCalibrated(threshold),
                calibration.ReferencesPass,
                calibration.Survivors,
                calibration.Problems),
            banks);
    }

    private static FieldSummary? LatestField(SqliteConnection connection, string bank)
    {
        (long Id, string At, string Release, int Passed, int Failed) run;
        using (SqliteCommand latest = Command(connection,
                   "SELECT id, at, release_run_id, passed, failed FROM field_runs WHERE bank = $bank ORDER BY id DESC LIMIT 1",
                   ("$bank", bank)))
        using (SqliteDataReader row = latest.ExecuteReader())
        {
            if (!row.Read())
            {
                return null;
            }

            run = (row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetInt32(3), row.GetInt32(4));
        }

        List<FieldEscape> escapes = [];
        using (SqliteCommand failed = Command(connection,
                   "SELECT case_name, outcome, severity, tags, details FROM field_cases WHERE field_run_id = $id AND outcome <> 'Passed'",
                   ("$id", run.Id)))
        using (SqliteDataReader row = failed.ExecuteReader())
        {
            while (row.Read())
            {
                escapes.Add(new FieldEscape(
                    Case: row.GetString(0),
                    Outcome: row.GetString(1),
                    Severity: row.IsDBNull(2) ? null : row.GetString(2),
                    Tags: FromJson(row.GetString(3)),
                    Details: FromJson(row.GetString(4))));
            }
        }

        return new FieldSummary(DateTimeOffset.Parse(run.At, CultureInfo.InvariantCulture), run.Release, run.Passed, run.Failed, escapes);
    }

    // ---- SQL helpers ----------------------------------------------------------------------------------------------
    //
    // `params ReadOnlySpan<T>` lets callers pass parameters inline without allocating an array per call.

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private void Execute(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    // SQLite returns every integer as a 64-bit value.
    private long ScalarInt64(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        return (long)command.ExecuteScalar()!;
    }

    private static string Iso(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static string Json(IReadOnlyList<string> values) => JsonSerializer.Serialize(values, VerifierJson.Default.IReadOnlyListString);

    private static IReadOnlyList<string> FromJson(string json) => JsonSerializer.Deserialize(json, VerifierJson.Default.ListString) ?? [];
}

/// <summary>
/// What <c>GET /scoreboard</c> returns: aggregates only, plus full field results.
/// </summary>
/// <param name="Calibration">The calibration for the instruments as they are now.</param>
/// <param name="Banks">One entry per bank.</param>
public sealed record Scoreboard(CalibrationSummary Calibration, IReadOnlyList<BankScore> Banks);

/// <summary>
/// The current calibration.
/// </summary>
/// <param name="At">When it ran.</param>
/// <param name="Fingerprint">The instruments it ran against.</param>
/// <param name="Mutants">Mutants run.</param>
/// <param name="Caught">Mutants caught.</param>
/// <param name="Score">The mutation score, 0 to 1.</param>
/// <param name="Threshold">The score needed to be calibrated.</param>
/// <param name="Calibrated">Whether the verifier will judge submissions.</param>
/// <param name="ReferencesPass">Whether every reference profile passes its holdout.</param>
/// <param name="Survivors">Mutants nobody caught: the holdout's blind spots.</param>
/// <param name="Problems">Anything that made calibration meaningless.</param>
public sealed record CalibrationSummary(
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
/// One bank's numbers.
/// </summary>
/// <param name="Bank">The bank id.</param>
/// <param name="HoldoutCases">Size of its holdout set. The size, never the contents.</param>
/// <param name="Submissions">Submissions received, across all runs.</param>
/// <param name="Accepted">Submissions accepted.</param>
/// <param name="Field">The latest field run, if any.</param>
public sealed record BankScore(string Bank, int HoldoutCases, int Submissions, int Accepted, FieldSummary? Field);

/// <summary>
/// The latest field run for a bank.
/// </summary>
/// <param name="At">When it ran.</param>
/// <param name="ReleaseRunId">The line run whose release was tested.</param>
/// <param name="Passed">Field cases passed.</param>
/// <param name="Failed">Field cases failed.</param>
/// <param name="Escapes">Every failed case, in full.</param>
public sealed record FieldSummary(DateTimeOffset At, string ReleaseRunId, int Passed, int Failed, IReadOnlyList<FieldEscape> Escapes);

/// <summary>
/// A field case a released profile got wrong: an escape.
/// </summary>
/// <param name="Case">The case name.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Severity">Severe, Moderate or Minor.</param>
/// <param name="Tags">What the case exercises.</param>
/// <param name="Details">What went wrong.</param>
public sealed record FieldEscape(string Case, string Outcome, string? Severity, IReadOnlyList<string> Tags, IReadOnlyList<string> Details);
