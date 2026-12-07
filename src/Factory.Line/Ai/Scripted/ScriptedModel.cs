using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Line.Workflow;
using Factory.Profiles;
using Microsoft.Extensions.AI;

namespace Factory.Line.Ai.Scripted;

/// <summary>
/// What the scripted stand-in "model" says at each station.
/// </summary>
/// <remarks>
/// <para>
/// Deterministic, so an offline run shows every path of the line the same way every time, and says nothing about how
/// a real model would do. Each bank exercises one loop:
/// </para>
/// <list type="bullet">
///   <item><b>aster-bank:</b> the first profile names a column that does not exist. The developer claims to be done
///         anyway; the dev-test station checks for itself and sends it back. (Trust the gate, not the model.)</item>
///   <item><b>birch-savings:</b> the first profile forgets the thousands separator. No sample reaches a thousand, so
///         it passes the samples; the verifier's holdout rejects it with the tag <c>thousands</c>, and the second
///         version is accepted. (The holdout catches what the samples cannot show.)</item>
///   <item><b>dogwood-credit, the demo bank:</b> the first profile skips rows it cannot read, and the gatekeeper
///         refuses it. The second reads dates "MM/dd first, then dd/MM, to be safe". Every sample and every holdout
///         case is from the second half of a month, so it is accepted, and the field run's early-month file makes it
///         a severe escape. Once the verifier team adds the missing holdout case (<c>demo/holdout-fix</c>), the
///         holdout rejects the second version with the tag <c>dates</c> and the third, correct one is accepted.</item>
/// </list>
/// </remarks>
public static partial class ScriptedModel
{
    /// <summary>
    /// The script for <paramref name="station"/>.
    /// </summary>
    public static Func<ScriptedTurn, ChatResponse> For(string station) => station switch
    {
        Stations.Planner => Planner,
        Stations.Developer => Developer,
        _ => _ => Text($"(scripted) no script for station '{station}'"),
    };

    // ---- planner: structured output --------------------------------------------------------------------------------

    /// <summary>
    /// The planner is asked for an <see cref="ImportPlan"/> as structured output.
    /// </summary>
    /// <remarks>
    /// Agent Framework puts a JSON schema in the request's response format and parses the JSON answer back into the
    /// record; the script just answers JSON.
    /// </remarks>
    private static ChatResponse Planner(ScriptedTurn turn)
    {
        ImportPlan plan = BankOf(turn) switch
        {
            "birch-savings" => new ImportPlan(
                Delimiter: ";",
                HeaderLine: 4,
                DateFormat: "dd.MM.yyyy",
                NumberFormat: "42,50 (comma decimal)",
                AmountRule: "Soll is money out, Haben is money in; exactly one is filled",
                RowsToSkip: ["the three account lines above the header"],
                OpenQuestions: ["No sample amount reaches a thousand: is the thousands separator '.'?"]),

            "dogwood-credit" => new ImportPlan(
                Delimiter: "tab",
                HeaderLine: 1,
                DateFormat: "dd/MM/yyyy",
                NumberFormat: "1,099.00 (comma thousands, dot decimal)",
                AmountRule: "Paid out is money out, Paid in is money in",
                RowsToSkip: ["BALANCE BROUGHT FORWARD"],
                OpenQuestions: ["Every sample date is after the 12th, so day and month order cannot be confirmed: "
                    + "can we have an export from early in a month?"]),

            _ => new ImportPlan(
                Delimiter: ",",
                HeaderLine: 1,
                DateFormat: "yyyy-MM-dd",
                NumberFormat: "-1150.00 (signed, dot decimal)",
                AmountRule: "Amount is signed; negative is money out",
                RowsToSkip: [],
                OpenQuestions: []),
        };

        return Text(JsonSerializer.Serialize(plan, LineJson.Default.ImportPlan));
    }

    // ---- developer: tool calls -------------------------------------------------------------------------------------

    /// <summary>
    /// The developer works through its tools the way a model would: look at the samples, write the profile, run the
    /// dev tests, then answer.
    /// </summary>
    /// <remarks>
    /// Each step is a <see cref="FunctionCallContent"/>; Agent Framework's function-invocation loop runs the real tool
    /// and calls the "model" again with the result.
    /// </remarks>
    private static ChatResponse Developer(ScriptedTurn turn)
    {
        string bank = BankOf(turn);
        IReadOnlyList<ImportProfile> versions = Versions(bank);
        int written = turn.AllCalls.Count(call => call.Name == "write_profile");
        ImportProfile next = versions[Math.Min(written, versions.Count - 1)];
        string? lastCall = turn.SinceLastUserMessage
            .SelectMany(message => message.Contents.OfType<FunctionCallContent>())
            .LastOrDefault()?.Name;

        return lastCall switch
        {
            null when written == 0 => Call("list_samples"),
            "list_samples" => Call("read_sample", ("name", FirstSampleName(turn) ?? "unknown")),
            null or "read_sample" => Call("write_profile", ("profile", next.ToJson())),
            "write_profile" => Call("run_dev_tests"),

            // A sloppy model: it claims success whatever the tests said. The dev-test station checks for itself.
            _ => Text($"Version {written} of the {bank} profile is written and I believe it handles the samples."),
        };
    }

    /// <summary>
    /// The profiles the scripted developer writes for a bank, in order. The last is correct.
    /// </summary>
    private static IReadOnlyList<ImportProfile> Versions(string bank) => bank switch
    {
        "birch-savings" => BirchVersions(),
        "dogwood-credit" => DogwoodVersions(),
        _ => AsterVersions(),
    };

    private static IReadOnlyList<ImportProfile> AsterVersions()
    {
        ImportProfile correct = new()
        {
            Delimiter = ",",
            HeaderLine = 1,
            Columns = new()
            {
                Date = "Date",
                Description = "Description",
                Amount = "Amount",
            },
            DateFormats = ["yyyy-MM-dd"],
            DecimalSeparator = ".",
        };

        // v1 guesses a column name instead of reading the header.
        ImportProfile guessedColumn = correct with { Columns = correct.Columns with { Amount = "Amount (EUR)" } };

        return [guessedColumn, correct];
    }

    private static IReadOnlyList<ImportProfile> BirchVersions()
    {
        ImportProfile correct = new()
        {
            Delimiter = ";",
            HeaderLine = 4,
            Columns = new()
            {
                Date = "Buchungstag",
                Description = "Verwendungszweck",
                Debit = "Soll",
                Credit = "Haben",
            },
            DateFormats = ["dd.MM.yyyy"],
            DecimalSeparator = ",",
            ThousandsSeparator = ".",
        };

        // v1 forgets the thousands separator: no sample shows one.
        ImportProfile noThousands = correct with { ThousandsSeparator = null };

        return [noThousands, correct];
    }

    private static IReadOnlyList<ImportProfile> DogwoodVersions()
    {
        ImportProfile correct = new()
        {
            Delimiter = "tab",
            HeaderLine = 1,
            Columns = new()
            {
                Date = "Date",
                Description = "Details",
                Debit = "Paid out",
                Credit = "Paid in",
            },
            DateFormats = ["dd/MM/yyyy"],
            DecimalSeparator = ".",
            ThousandsSeparator = ",",
            SkipRowsStartingWith = ["BALANCE BROUGHT FORWARD"],
        };

        // v2: "accept both orders, to be safe with whatever the bank sends".
        ImportProfile lenientDates = correct with { DateFormats = ["MM/dd/yyyy", "dd/MM/yyyy"] };

        // v1 also gets past the balance line by skipping every row it cannot read; the gatekeeper refuses that.
        ImportProfile skipsBadRows = lenientDates with { OnBadRow = BadRow.Skip, SkipRowsStartingWith = [] };

        return [skipsBadRows, lenientDates, correct];
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static string BankOf(ScriptedTurn turn) =>
        BankLine().Match(turn.FirstUserText) is { Success: true } match ? match.Groups[1].Value : "aster-bank";

    private static string? FirstSampleName(ScriptedTurn turn) =>
        turn.SinceLastUserMessage
            .SelectMany(m => m.Contents.OfType<FunctionResultContent>())
            .Select(result => SampleLine().Match(result.Result?.ToString() ?? ""))
            .FirstOrDefault(match => match.Success)?.Groups[1].Value;

    private static ChatResponse Text(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static ChatResponse Call(string name, params ReadOnlySpan<(string Key, object? Value)> arguments)
    {
        var values = new Dictionary<string, object?>(arguments.Length);
        foreach ((string key, object? value) in arguments)
        {
            values[key] = value;
        }

        var call = new FunctionCallContent($"call_{Guid.CreateVersion7():N}", name, values);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]));
    }

    [GeneratedRegex(@"^bank:\s*([a-z0-9-]+)", RegexOptions.Multiline)]
    private static partial Regex BankLine();

    [GeneratedRegex(@"^- ([a-z0-9-]+)\b", RegexOptions.Multiline)]
    private static partial Regex SampleLine();
}
