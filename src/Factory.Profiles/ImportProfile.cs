using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Factory.Profiles;

/// <summary>
/// The factory's product: how to read one bank's CSV export into transactions.
/// </summary>
/// <remarks>
/// <para>
/// A profile is data, not code. The <see cref="ProfileEngine"/> applies it; the factory only decides its values. That
/// keeps the product small enough to verify, and means nothing the factory produces ever runs as code.
/// </para>
/// <para>
/// The <c>[Description]</c> attributes are written for the model: the developer agent is told this format in its
/// prompt, and the verifier publishes it as part of its contract.
/// </para>
/// <example>
/// <code language="json">
/// {
///   "delimiter": ";",
///   "headerLine": 4,
///   "columns": { "date": "Buchungstag", "description": "Verwendungszweck", "debit": "Soll", "credit": "Haben" },
///   "dateFormats": [ "dd.MM.yyyy" ],
///   "decimalSeparator": ",",
///   "thousandsSeparator": ".",
///   "skipRowsStartingWith": [],
///   "onBadRow": "reject"
/// }
/// </code>
/// </example>
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImportProfile
{
    /// <summary>
    /// The field separator.
    /// </summary>
    [Description("The field separator: \",\", \";\" or \"tab\".")]
    public required string Delimiter { get; init; }

    /// <summary>
    /// The 1-based line number of the header row; every line above it is skipped.
    /// </summary>
    [Description("The 1-based line number of the header row. Every line above it is skipped.")]
    public int HeaderLine { get; init; } = 1;

    /// <summary>
    /// Which header names hold which field.
    /// </summary>
    [Description("Which header names hold the date, the description and the amount.")]
    public required ProfileColumns Columns { get; init; }

    /// <summary>
    /// The date formats to try, in order; the first one that parses wins.
    /// </summary>
    [Description("The .NET date formats to try, in order, for example [\"dd.MM.yyyy\"]. The first that parses wins.")]
    public required IReadOnlyList<string> DateFormats { get; init; }

    /// <summary>
    /// The decimal separator in amounts.
    /// </summary>
    [Description("The decimal separator in amounts: \".\" or \",\".")]
    public required string DecimalSeparator { get; init; }

    /// <summary>
    /// The thousands separator in amounts, if the bank uses one.
    /// </summary>
    [Description("The thousands separator in amounts (\".\", \",\", \" \" or \"'\"), "
        + "or null when the bank uses none.")]
    public string? ThousandsSeparator { get; init; }

    /// <summary>
    /// Rows whose description starts with one of these are not transactions and are skipped.
    /// </summary>
    [Description("Rows whose description starts with one of these texts are not transactions and are skipped, "
        + "for example [\"BALANCE BROUGHT FORWARD\"].")]
    public IReadOnlyList<string> SkipRowsStartingWith { get; init; } = [];

    /// <summary>
    /// What to do with a row the profile cannot read: <c>reject</c> the whole file, or <c>skip</c> the row.
    /// </summary>
    [Description("What to do with a row that cannot be read: \"reject\" the whole file or \"skip\" the row.")]
    public string OnBadRow { get; init; } = BadRow.Reject;

    /// <summary>
    /// The delimiter as the one character the engine splits on.
    /// </summary>
    [JsonIgnore]
    public char DelimiterChar => Delimiter switch
    {
        "tab" or "\\t" or "\t" => '\t',
        [char single] => single,
        _ => '\0',
    };

    /// <summary>
    /// Reads a profile from JSON and checks it, collecting every problem rather than stopping at the first.
    /// </summary>
    /// <param name="json">The profile as JSON text, as the developer agent wrote it.</param>
    /// <param name="profile">The profile, when there are no problems.</param>
    /// <param name="problems">What is wrong with it, in words a developer (model or person) can act on.</param>
    /// <returns>True when the profile can be used.</returns>
    public static bool TryParse(
        string json,
        [NotNullWhen(true)] out ImportProfile? profile,
        out IReadOnlyList<string> problems)
    {
        try
        {
            profile = JsonSerializer.Deserialize(json, ProfileJson.Default.ImportProfile);
        }
        catch (JsonException invalid)
        {
            profile = null;
            problems = [$"The profile is not valid JSON for this format: {invalid.Message}"];
            return false;
        }

        problems = profile is null ? ["The profile is empty."] : profile.Validate();
        if (problems.Count > 0)
        {
            profile = null;
        }

        return profile is not null;
    }

    /// <summary>
    /// The profile as indented JSON.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(this, ProfileJson.Default.ImportProfile);

    /// <summary>
    /// Checks the values make sense on their own, before any file is read.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> problems = [];

        if (DelimiterChar is '\0' or '"' || char.IsLetterOrDigit(DelimiterChar))
        {
            problems.Add($"delimiter '{Delimiter}' must be one character such as \",\" or \";\", or \"tab\".");
        }

        if (HeaderLine < 1)
        {
            problems.Add("headerLine must be 1 or more.");
        }

        if (string.IsNullOrWhiteSpace(Columns.Date) || string.IsNullOrWhiteSpace(Columns.Description))
        {
            problems.Add("columns.date and columns.description are required.");
        }

        bool signed = !string.IsNullOrWhiteSpace(Columns.Amount);
        bool split = !string.IsNullOrWhiteSpace(Columns.Debit) && !string.IsNullOrWhiteSpace(Columns.Credit);
        if (signed == split)
        {
            problems.Add("give either columns.amount (one signed column) or both columns.debit and columns.credit.");
        }

        if (DateFormats.Count == 0)
        {
            problems.Add("dateFormats needs at least one format.");
        }

        foreach (string format in DateFormats.Where(format => !IsDateFormat(format)))
        {
            problems.Add($"'{format}' is not a usable date format.");
        }

        if (DecimalSeparator is not ("." or ","))
        {
            problems.Add("decimalSeparator must be \".\" or \",\".");
        }

        if (ThousandsSeparator is { Length: > 0 } thousands
            && (thousands is not ("." or "," or " " or "'") || thousands == DecimalSeparator))
        {
            problems.Add("thousandsSeparator must be \".\", \",\", \" \" or \"'\", "
                + "different from the decimal separator, or null.");
        }

        if (OnBadRow is not (BadRow.Reject or BadRow.Skip))
        {
            problems.Add("onBadRow must be \"reject\" or \"skip\".");
        }

        return problems;
    }

    // A usable format writes a date it can read back: this rules out typos such as "dd.MM.yyy" and "DD/MM/YYYY".
    private static bool IsDateFormat(string format)
    {
        var probe = new DateOnly(2027, 11, 23);
        try
        {
            string text = probe.ToString(format, CultureInfo.InvariantCulture);
            bool readBack = DateOnly.TryParseExact(
                text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly back);
            return readBack && back == probe;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// Which header names hold which field. Either <see cref="Amount"/>, or both <see cref="Debit"/> and
/// <see cref="Credit"/>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProfileColumns
{
    /// <summary>
    /// The booking date column.
    /// </summary>
    [Description("The header of the booking date column.")]
    public required string Date { get; init; }

    /// <summary>
    /// The description (purpose, details, payee) column.
    /// </summary>
    [Description("The header of the description column (purpose, details or payee).")]
    public required string Description { get; init; }

    /// <summary>
    /// One signed amount column: negative is money out.
    /// </summary>
    [Description("The header of a single signed amount column (negative is money out), or null.")]
    public string? Amount { get; init; }

    /// <summary>
    /// The money-out column, written as a positive number.
    /// </summary>
    [Description("The header of the money-out column, when money out and money in are separate columns, or null.")]
    public string? Debit { get; init; }

    /// <summary>
    /// The money-in column.
    /// </summary>
    [Description("The header of the money-in column, when money out and money in are separate columns, or null.")]
    public string? Credit { get; init; }
}

/// <summary>
/// The values of <see cref="ImportProfile.OnBadRow"/>.
/// </summary>
public static class BadRow
{
    /// <summary>
    /// Refuse the whole file: loud, and safe.
    /// </summary>
    public const string Reject = "reject";

    /// <summary>
    /// Drop the row and carry on: quiet, and a way to lose money without anyone noticing.
    /// </summary>
    public const string Skip = "skip";
}
