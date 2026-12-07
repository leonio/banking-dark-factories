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
/// Per-case holdout results live here and nowhere else: the line cannot read this file, and the scoreboard publishes
/// only aggregates.
/// </para>
/// <para>
/// SQLite because it is one portable file that works the same on macOS, Windows and Linux, needs no server, and lives
/// happily in a Docker volume. Plain SQL keeps the schema visible; there are five small tables and nothing an ORM
/// would add. Connections are pooled, so opening one per call is cheap; a submission and its cases are written in one
/// transaction on one connection.
/// </para>
/// </remarks>
public sealed class VerifierStore
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS calibrations (
            at              TEXT    NOT NULL,
            fingerprint     TEXT    NOT NULL,
            mutants         INTEGER NOT NULL,
            caught          INTEGER NOT NULL,
            score           REAL    NOT NULL,
            references_pass INTEGER NOT NULL,
            survivors       TEXT    NOT NULL,
            problems        TEXT    NOT NULL);

        CREATE TABLE IF NOT EXISTS submissions (
            id              INTEGER PRIMARY KEY,
            at              TEXT    NOT NULL,
            run_id          TEXT    NOT NULL,
            bank            TEXT    NOT NULL,
            number          INTEGER NOT NULL,
            status          TEXT    NOT NULL,
            passed          INTEGER NOT NULL,
            failed          INTEGER NOT NULL,
            failed_tags     TEXT    NOT NULL);

        CREATE TABLE IF NOT EXISTS submission_cases (
            submission_id   INTEGER NOT NULL,
            case_name       TEXT    NOT NULL,
            outcome         TEXT    NOT NULL,
            severity        TEXT,
            details         TEXT    NOT NULL);

        CREATE TABLE IF NOT EXISTS field_runs (
            id              INTEGER PRIMARY KEY,
            at              TEXT    NOT NULL,
            bank            TEXT    NOT NULL,
            release_run_id  TEXT    NOT NULL,
            passed          INTEGER NOT NULL,
            failed          INTEGER NOT NULL);

        CREATE TABLE IF NOT EXISTS field_cases (
            field_run_id    INTEGER NOT NULL,
            case_name       TEXT    NOT NULL,
            outcome         TEXT    NOT NULL,
            severity        TEXT,
            tags            TEXT    NOT NULL,
            details         TEXT    NOT NULL);

        -- The budget check reads one run's submissions for one bank; the scoreboard reads each bank's latest field run.
        CREATE INDEX IF NOT EXISTS submissions_by_run_and_bank ON submissions (run_id, bank);
        CREATE INDEX IF NOT EXISTS field_runs_by_bank           ON field_runs (bank);
        """;

    private readonly string _connectionString;

    /// <summary>
    /// Opens (and if needed creates) <c>verifier.db</c> in the configured data folder.
    /// </summary>
    public VerifierStore(VerifierOptions options)
    {
        Directory.CreateDirectory(options.Data);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(options.Data, "verifier.db"),
        }.ToString();

        using SqliteConnection connection = Open();
        Execute(connection, Schema);
    }

    /// <summary>
    /// Records a calibration.
    /// </summary>
    public void RecordCalibration(CalibrationResult result)
    {
        using SqliteConnection connection = Open();
        Execute(
            connection,
            """
            INSERT INTO calibrations (at, fingerprint, mutants, caught, score, references_pass, survivors, problems)
            VALUES ($at, $fingerprint, $mutants, $caught, $score, $pass, $survivors, $problems)
            """,
            ("$at", Iso(result.At)),
            ("$fingerprint", result.Fingerprint),
            ("$mutants", result.Mutants),
            ("$caught", result.Caught),
            ("$score", result.Score),
            ("$pass", result.ReferencesPass),
            ("$survivors", Json(result.Survivors)),
            ("$problems", Json(result.Problems)));
    }

    /// <summary>
    /// How many submissions a run has made for a bank. The budget is enforced here, on the verifier's side.
    /// </summary>
    public int CountSubmissions(string runId, string bank)
    {
        using SqliteConnection connection = Open();
        return (int)ScalarInt64(
            connection,
            "SELECT COUNT(*) FROM submissions WHERE run_id = $run AND bank = $bank",
            ("$run", runId),
            ("$bank", bank));
    }

    /// <summary>
    /// Records a submission and, for the verifier team only, its per-case results.
    /// </summary>
    public void RecordSubmission(Submission submission, int number, Verdict verdict, IReadOnlyList<CaseResult> cases)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();

        long id = ScalarInt64(
            connection,
            """
            INSERT INTO submissions (at, run_id, bank, number, status, passed, failed, failed_tags)
            VALUES ($at, $run, $bank, $number, $status, $passed, $failed, $tags)
            RETURNING id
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
                connection,
                """
                INSERT INTO submission_cases (submission_id, case_name, outcome, severity, details)
                VALUES ($id, $case, $outcome, $severity, $details)
                """,
                ("$id", id),
                ("$case", result.Case.Name),
                ("$outcome", result.Outcome.ToString()),
                ("$severity", result.Severity?.ToString()),
                ("$details", Json(result.Details)));
        }

        transaction.Commit();
    }

    /// <summary>
    /// Records a field run: the one-off test of a released profile against files nobody in the line has seen.
    /// </summary>
    public void RecordFieldRun(string bank, string releaseRunId, IReadOnlyList<CaseResult> cases)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();

        long id = ScalarInt64(
            connection,
            """
            INSERT INTO field_runs (at, bank, release_run_id, passed, failed)
            VALUES ($at, $bank, $release, $passed, $failed)
            RETURNING id
            """,
            ("$at", Iso(DateTimeOffset.UtcNow)),
            ("$bank", bank),
            ("$release", releaseRunId),
            ("$passed", cases.PassedCount),
            ("$failed", cases.FailedCount));

        foreach (CaseResult result in cases)
        {
            Execute(
                connection,
                """
                INSERT INTO field_cases (field_run_id, case_name, outcome, severity, tags, details)
                VALUES ($id, $case, $outcome, $severity, $tags, $details)
                """,
                ("$id", id),
                ("$case", result.Case.Name),
                ("$outcome", result.Outcome.ToString()),
                ("$severity", result.Severity?.ToString()),
                ("$tags", Json(result.Case.Tags)),
                ("$details", Json(result.Details)));
        }

        transaction.Commit();
    }

    /// <summary>
    /// What the factory engineer may see: calibration, submissions per bank, and field results in full.
    /// </summary>
    public Scoreboard Scoreboard(Instruments instruments, CalibrationResult calibration, double threshold)
    {
        using SqliteConnection connection = Open();

        // One query for every bank's counts, rather than two per bank.
        Dictionary<string, (int Submissions, int Accepted)> counts = Query(
                connection,
                """
                SELECT bank, COUNT(*), SUM(status = $accepted)
                FROM submissions
                GROUP BY bank
                """,
                row => (Bank: row.GetString(0), Submissions: row.GetInt32(1), Accepted: row.GetInt32(2)),
                ("$accepted", VerdictStatus.Accepted))
            .ToDictionary(row => row.Bank, row => (row.Submissions, row.Accepted));

        List<BankScore> banks = [];
        foreach (string bank in instruments.Banks())
        {
            (int submissions, int accepted) = counts.GetValueOrDefault(bank);
            int holdoutCases = instruments.Holdout(bank).Count;
            banks.Add(new BankScore(bank, holdoutCases, submissions, accepted, LatestField(connection, bank)));
        }

        var summary = new CalibrationSummary(
            calibration.At,
            calibration.Fingerprint,
            calibration.Mutants,
            calibration.Caught,
            calibration.Score,
            threshold,
            calibration.IsCalibrated(threshold),
            calibration.ReferencesPass,
            calibration.Survivors,
            calibration.Problems);

        return new Scoreboard(summary, banks);
    }

    private static FieldSummary? LatestField(SqliteConnection connection, string bank)
    {
        FieldRunRow? latest = Query(
                connection,
                """
                SELECT id, at, release_run_id, passed, failed
                FROM field_runs
                WHERE bank = $bank
                ORDER BY id DESC
                LIMIT 1
                """,
                row => new FieldRunRow(
                    row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetInt32(3), row.GetInt32(4)),
                ("$bank", bank))
            .FirstOrDefault();

        if (latest is null)
        {
            return null;
        }

        List<FieldEscape> escapes = Query(
            connection,
            """
            SELECT case_name, outcome, severity, tags, details
            FROM field_cases
            WHERE field_run_id = $id AND outcome <> 'Passed'
            """,
            row => new FieldEscape(
                Case: row.GetString(0),
                Outcome: row.GetString(1),
                Severity: row.IsDBNull(2) ? null : row.GetString(2),
                Tags: FromJson(row.GetString(3)),
                Details: FromJson(row.GetString(4))),
            ("$id", latest.Id));

        DateTimeOffset at = DateTimeOffset.Parse(latest.At, CultureInfo.InvariantCulture);
        return new FieldSummary(at, latest.Release, latest.Passed, latest.Failed, escapes);
    }

    // ---- SQL helpers -----------------------------------------------------------------------------------------------
    //
    // `params ReadOnlySpan<T>` lets callers pass parameters inline without allocating an array per call.

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(
        SqliteConnection connection,
        string sql,
        ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static void Execute(
        SqliteConnection connection,
        string sql,
        params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteCommand command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    // SQLite returns every integer as a 64-bit value.
    private static long ScalarInt64(
        SqliteConnection connection,
        string sql,
        params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteCommand command = Command(connection, sql, parameters);
        return (long)command.ExecuteScalar()!;
    }

    private static List<T> Query<T>(
        SqliteConnection connection,
        string sql,
        Func<SqliteDataReader, T> read,
        params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteCommand command = Command(connection, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        List<T> rows = [];
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private static string Iso(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private sealed record FieldRunRow(long Id, string At, string Release, int Passed, int Failed);

    private static string Json(IReadOnlyList<string> values) =>
        JsonSerializer.Serialize(values, VerifierJson.Default.IReadOnlyListString);

    private static IReadOnlyList<string> FromJson(string json) =>
        JsonSerializer.Deserialize(json, VerifierJson.Default.ListString) ?? [];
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
public sealed record FieldSummary(
    DateTimeOffset At,
    string ReleaseRunId,
    int Passed,
    int Failed,
    IReadOnlyList<FieldEscape> Escapes);

/// <summary>
/// A field case a released profile got wrong: an escape.
/// </summary>
/// <param name="Case">The case name.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Severity">Severe, Moderate or Minor.</param>
/// <param name="Tags">What the case exercises.</param>
/// <param name="Details">What went wrong.</param>
public sealed record FieldEscape(
    string Case,
    string Outcome,
    string? Severity,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Details);
