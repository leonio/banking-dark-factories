using System.Globalization;
using System.Text.Json;
using Factory.Line.Workflow;
using Microsoft.Data.Sqlite;

namespace Factory.Line.Records;

/// <summary>
/// The line's own records, in <c>factory.db</c>: runs, what each station said, the verifier's verdicts, and every
/// station's conversation.
/// </summary>
/// <remarks>
/// <para>
/// Traces show the shape and timing of a run and live in the dashboard's memory; these records survive it, and are
/// what the control room reads. SQLite in WAL mode, so the control room can read while a run writes.
/// </para>
/// <para>
/// Plain SQL keeps the schema visible; there are four small tables and nothing an ORM would add.
/// </para>
/// </remarks>
public sealed class RunStore
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS runs (
            run_id          TEXT    PRIMARY KEY,
            bank            TEXT    NOT NULL,
            started_at      TEXT    NOT NULL,
            finished_at     TEXT,
            provider        TEXT    NOT NULL,
            model           TEXT    NOT NULL,
            station_version TEXT    NOT NULL,
            trace_id        TEXT,
            accepted        INTEGER,
            reason          TEXT,
            submissions     INTEGER NOT NULL DEFAULT 0,
            input_tokens    INTEGER NOT NULL DEFAULT 0,
            output_tokens   INTEGER NOT NULL DEFAULT 0,
            calls           INTEGER NOT NULL DEFAULT 0,
            cost            REAL    NOT NULL DEFAULT 0,
            open_questions  TEXT    NOT NULL DEFAULT '[]',
            profile_hash    TEXT);

        CREATE TABLE IF NOT EXISTS events (
            id              INTEGER PRIMARY KEY,
            run_id          TEXT    NOT NULL,
            at              TEXT    NOT NULL,
            station         TEXT    NOT NULL,
            message         TEXT    NOT NULL);

        CREATE TABLE IF NOT EXISTS submissions (
            run_id          TEXT    NOT NULL,
            number          INTEGER NOT NULL,
            status          TEXT    NOT NULL,
            passed          INTEGER NOT NULL,
            failed          INTEGER NOT NULL,
            failed_tags     TEXT    NOT NULL);

        CREATE TABLE IF NOT EXISTS transcript (
            run_id          TEXT    NOT NULL,
            seq             INTEGER NOT NULL,
            station         TEXT    NOT NULL,
            role            TEXT    NOT NULL,
            kind            TEXT    NOT NULL,
            name            TEXT,
            content         TEXT    NOT NULL);

        -- The run page reads everything about one run; these keep that quick as the runs pile up.
        CREATE INDEX IF NOT EXISTS events_by_run      ON events (run_id);
        CREATE INDEX IF NOT EXISTS submissions_by_run ON submissions (run_id);
        CREATE INDEX IF NOT EXISTS transcript_by_run  ON transcript (run_id);
        """;

    private const string SelectRuns = """
        SELECT run_id, bank, started_at, finished_at, provider, model, station_version, trace_id, accepted, reason,
               submissions, input_tokens, output_tokens, calls, cost, open_questions, profile_hash
        FROM runs
        """;

    private readonly string _connectionString;

    /// <summary>
    /// Opens (and if needed creates) <c>factory.db</c> in the data folder.
    /// </summary>
    public RunStore(FactoryOptions options)
    {
        Directory.CreateDirectory(options.Data);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(options.Data, "factory.db"),
        }.ToString();

        Execute(Schema);
    }

    /// <summary>
    /// Records that a run started.
    /// </summary>
    public void StartRun(
        string runId,
        string bank,
        string provider,
        string model,
        string stationVersion,
        string? traceId) => Execute(
        """
        INSERT INTO runs (run_id, bank, started_at, provider, model, station_version, trace_id)
        VALUES ($run, $bank, $at, $provider, $model, $version, $trace)
        """,
        ("$run", runId),
        ("$bank", bank),
        ("$at", Now()),
        ("$provider", provider),
        ("$model", model),
        ("$version", stationVersion),
        ("$trace", traceId));

    /// <summary>
    /// Records what a station said.
    /// </summary>
    public void RecordEvent(string runId, string station, string message) => Execute(
        """
        INSERT INTO events (run_id, at, station, message)
        VALUES ($run, $at, $station, $message)
        """,
        ("$run", runId),
        ("$at", Now()),
        ("$station", station),
        ("$message", message));

    /// <summary>
    /// Records a verdict from the verifier: counts and tags, all the line ever gets.
    /// </summary>
    public void RecordSubmission(string runId, VerdictView verdict) => Execute(
        """
        INSERT INTO submissions (run_id, number, status, passed, failed, failed_tags)
        VALUES ($run, $number, $status, $passed, $failed, $tags)
        """,
        ("$run", runId),
        ("$number", verdict.SubmissionNumber),
        ("$status", verdict.Status),
        ("$passed", verdict.Passed),
        ("$failed", verdict.Failed),
        ("$tags", Json(verdict.FailedTags)));

    /// <summary>
    /// Records one transcript entry.
    /// </summary>
    public void RecordTranscript(
        string runId,
        int seq,
        string station,
        string role,
        string kind,
        string? name,
        string content) => Execute(
        """
        INSERT INTO transcript (run_id, seq, station, role, kind, name, content)
        VALUES ($run, $seq, $station, $role, $kind, $name, $content)
        """,
        ("$run", runId),
        ("$seq", seq),
        ("$station", station),
        ("$role", role),
        ("$kind", kind),
        ("$name", name),
        ("$content", content));

    /// <summary>
    /// Records how a run ended.
    /// </summary>
    public void FinishRun(LineRun run, RunOutcome outcome, decimal cost) => Execute(
        """
        UPDATE runs
        SET finished_at    = $at,
            accepted       = $accepted,
            reason         = $reason,
            submissions    = $submissions,
            input_tokens   = $input,
            output_tokens  = $output,
            calls          = $calls,
            cost           = $cost,
            open_questions = $questions,
            profile_hash   = $hash
        WHERE run_id = $run
        """,
        ("$run", run.RunId),
        ("$at", Now()),
        ("$accepted", outcome.Accepted),
        ("$reason", outcome.Reason),
        ("$submissions", run.Submissions),
        ("$input", run.Meter.InputTokens),
        ("$output", run.Meter.OutputTokens),
        ("$calls", run.Meter.Calls),
        ("$cost", (double)cost),
        ("$questions", Json(run.OpenQuestions)),
        ("$hash", outcome.ProfileHash));

    /// <summary>
    /// Every run, newest first.
    /// </summary>
    public IReadOnlyList<RunRow> Runs() => Query($"{SelectRuns} ORDER BY started_at DESC", ReadRun);

    /// <summary>
    /// One run, or <see langword="null"/>.
    /// </summary>
    public RunRow? Run(string runId) =>
        Query($"{SelectRuns} WHERE run_id = $run", ReadRun, ("$run", runId)).FirstOrDefault();

    /// <summary>
    /// What the stations said during a run, in order.
    /// </summary>
    public IReadOnlyList<EventRow> Events(string runId) => Query(
        "SELECT at, station, message FROM events WHERE run_id = $run ORDER BY id",
        row => new EventRow(Time(row.GetString(0)), row.GetString(1), row.GetString(2)),
        ("$run", runId));

    /// <summary>
    /// The verifier's verdicts for a run, in order.
    /// </summary>
    public IReadOnlyList<SubmissionRow> Submissions(string runId) => Query(
        """
        SELECT number, status, passed, failed, failed_tags
        FROM submissions
        WHERE run_id = $run
        ORDER BY number
        """,
        row => new SubmissionRow(
            Number: row.GetInt32(0),
            Status: row.GetString(1),
            Passed: row.GetInt32(2),
            Failed: row.GetInt32(3),
            FailedTags: List(row.GetString(4))),
        ("$run", runId));

    /// <summary>
    /// A run's transcript, in order.
    /// </summary>
    public IReadOnlyList<TranscriptRow> Transcript(string runId) => Query(
        """
        SELECT seq, station, role, kind, name, content
        FROM transcript
        WHERE run_id = $run
        ORDER BY seq
        """,
        row => new TranscriptRow(
            Seq: row.GetInt32(0),
            Station: row.GetString(1),
            Role: row.GetString(2),
            Kind: row.GetString(3),
            Name: row.IsDBNull(4) ? null : row.GetString(4),
            Content: row.GetString(5)),
        ("$run", runId));

    private static RunRow ReadRun(SqliteDataReader row) => new(
        RunId: row.GetString(0),
        Bank: row.GetString(1),
        StartedAt: Time(row.GetString(2)),
        FinishedAt: row.IsDBNull(3) ? null : Time(row.GetString(3)),
        Provider: row.GetString(4),
        Model: row.GetString(5),
        StationVersion: row.GetString(6),
        TraceId: row.IsDBNull(7) ? null : row.GetString(7),
        Accepted: row.IsDBNull(8) ? null : row.GetBoolean(8),
        Reason: row.IsDBNull(9) ? null : row.GetString(9),
        Submissions: row.GetInt32(10),
        InputTokens: row.GetInt64(11),
        OutputTokens: row.GetInt64(12),
        Calls: row.GetInt32(13),
        Cost: (decimal)row.GetDouble(14),
        OpenQuestions: List(row.GetString(15)),
        ProfileHash: row.IsDBNull(16) ? null : row.GetString(16));

    // ---- SQL helpers -----------------------------------------------------------------------------------------------
    //
    // `params ReadOnlySpan<T>` lets callers pass parameters inline without allocating an array per call.

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Execute(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(
        string sql,
        Func<SqliteDataReader, T> read,
        params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        List<T> rows = [];
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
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

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static string Json(IEnumerable<string> values) =>
        JsonSerializer.Serialize([.. values], LineJson.Default.ListString);

    private static IReadOnlyList<string> List(string json) =>
        JsonSerializer.Deserialize(json, LineJson.Default.ListString) ?? [];
}

/// <summary>
/// One run of the line.
/// </summary>
public sealed record RunRow(
    string RunId,
    string Bank,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string Provider,
    string Model,
    string StationVersion,
    string? TraceId,
    bool? Accepted,
    string? Reason,
    int Submissions,
    long InputTokens,
    long OutputTokens,
    int Calls,
    decimal Cost,
    IReadOnlyList<string> OpenQuestions,
    string? ProfileHash)
{
    /// <summary>
    /// True once the run has ended, either way.
    /// </summary>
    public bool Finished => FinishedAt is not null;

    /// <summary>
    /// Input plus output tokens.
    /// </summary>
    public long Tokens => InputTokens + OutputTokens;
}

/// <summary>
/// What a station said.
/// </summary>
public sealed record EventRow(DateTimeOffset At, string Station, string Message);

/// <summary>
/// One verdict from the verifier.
/// </summary>
public sealed record SubmissionRow(int Number, string Status, int Passed, int Failed, IReadOnlyList<string> FailedTags)
{
    /// <summary>
    /// Holdout cases run.
    /// </summary>
    public int Total => Passed + Failed;
}

/// <summary>
/// One transcript entry.
/// </summary>
public sealed record TranscriptRow(int Seq, string Station, string Role, string Kind, string? Name, string Content);
