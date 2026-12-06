using System.Globalization;

namespace Factory.Profiles;

/// <summary>
/// One transaction, in the bank-neutral shape every profile produces.
/// </summary>
/// <param name="Date">The booking date.</param>
/// <param name="Amount">Positive is money in, negative is money out.</param>
/// <param name="Description">The purpose, details or payee, trimmed.</param>
public sealed record Transaction(DateOnly Date, decimal Amount, string Description);

/// <summary>
/// What applying a profile to a file gives: the transactions, or the reason the file was refused.
/// </summary>
/// <param name="Transactions">The transactions, in file order, when the file was read.</param>
/// <param name="Rejection">Why the file was refused, when it was.</param>
public sealed record ImportResult(IReadOnlyList<Transaction>? Transactions, string? Rejection)
{
    /// <summary>
    /// True when the file was refused.
    /// </summary>
    public bool Rejected => Rejection is not null;

    /// <summary>
    /// A file that was read.
    /// </summary>
    public static ImportResult Read(IReadOnlyList<Transaction> transactions) => new(transactions, null);

    /// <summary>
    /// A file that was refused.
    /// </summary>
    public static ImportResult Refused(string reason) => new(null, reason);
}

/// <summary>
/// Applies an <see cref="ImportProfile"/> to a CSV export. The fixed, trusted machine the factory's product runs on.
/// </summary>
/// <remarks>
/// <para>
/// Hand-written and owned by people, like a machine tool on a real factory floor. The factory tunes it (by writing a
/// profile); it never rebuilds it. That is what lets both the line and the verifier run a candidate safely: the worst
/// a bad profile can do is read a file wrongly.
/// </para>
/// <para>
/// Deliberately literal. The date formats are tried in the order given, a row that cannot be read is handled exactly
/// as <see cref="ImportProfile.OnBadRow"/> says, and nothing is guessed. If a profile is wrong, the engine is wrong
/// in the same way every time, which is what lets a test set catch it.
/// </para>
/// </remarks>
public static class ProfileEngine
{
    /// <summary>
    /// Reads <paramref name="csv"/> with <paramref name="profile"/>.
    /// </summary>
    public static ImportResult Import(ImportProfile profile, string csv)
    {
        string[] lines = csv.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (lines.Length < profile.HeaderLine)
        {
            return ImportResult.Refused($"the file has {lines.Length} lines; the header should be on line {profile.HeaderLine}");
        }

        // Columns are found by header name, not position: a bank that adds or reorders columns still reads.
        string[] header = Split(lines[profile.HeaderLine - 1], profile.DelimiterChar);
        int Column(string? name) => name is null ? -1 : Array.FindIndex(header, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));

        ProfileColumns columns = profile.Columns;
        string?[] wanted = [columns.Date, columns.Description, columns.Amount, columns.Debit, columns.Credit];
        if (wanted.FirstOrDefault(name => name is not null && Column(name) < 0) is { } missing)
        {
            return ImportResult.Refused($"the header has no column '{missing}' (it has: {string.Join(", ", header)})");
        }

        var reader = new RowReader(profile, Column(columns.Date), Column(columns.Description),
            Column(columns.Amount), Column(columns.Debit), Column(columns.Credit));

        List<Transaction> transactions = [];
        for (int index = profile.HeaderLine; index < lines.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                continue;
            }

            string[] fields = Split(lines[index], profile.DelimiterChar);
            string description = reader.Field(fields, reader.Description);
            if (profile.SkipRowsStartingWith.Any(prefix => description.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (reader.TryRead(fields, out Transaction? transaction, out string problem))
            {
                transactions.Add(transaction);
            }
            else if (profile.OnBadRow != BadRow.Skip)
            {
                return ImportResult.Refused($"line {index + 1}: {problem}");
            }
        }

        return ImportResult.Read(transactions);
    }

    /// <summary>
    /// Splits one line into fields. Double quotes protect delimiters inside a field; <c>""</c> is a quote.
    /// </summary>
    public static string[] Split(string line, char delimiter)
    {
        List<string> fields = [];
        var field = new System.Text.StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
            {
                field.Append('"');
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == delimiter && !quoted)
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString().Trim());
        return [.. fields];
    }

    /// <summary>
    /// Reads one row once the columns are known.
    /// </summary>
    private sealed record RowReader(ImportProfile Profile, int Date, int Description, int Amount, int Debit, int Credit)
    {
        public string Field(string[] fields, int index) => index >= 0 && index < fields.Length ? fields[index] : "";

        public bool TryRead(string[] fields, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Transaction? transaction, out string problem)
        {
            transaction = null;
            string dateText = Field(fields, Date);
            if (!TryDate(dateText, out DateOnly date))
            {
                problem = $"'{dateText}' is not a date in {string.Join(" or ", Profile.DateFormats)}";
                return false;
            }

            decimal amount;
            if (Amount >= 0)
            {
                if (!TryAmount(Field(fields, Amount), out amount, out problem))
                {
                    return false;
                }
            }
            else
            {
                string debit = Field(fields, Debit);
                string credit = Field(fields, Credit);
                if (debit.Length > 0 == credit.Length > 0)
                {
                    problem = "exactly one of the money-out and money-in columns must be filled";
                    return false;
                }

                if (!TryAmount(debit.Length > 0 ? debit : credit, out decimal value, out problem))
                {
                    return false;
                }

                amount = debit.Length > 0 ? -Math.Abs(value) : Math.Abs(value);
            }

            transaction = new Transaction(date, amount, Field(fields, Description));
            problem = "";
            return true;
        }

        // The formats are tried in the order the profile lists them, and the first that parses wins. A profile that
        // lists two orders "to be safe" gets exactly what it asked for.
        private bool TryDate(string text, out DateOnly date)
        {
            foreach (string format in Profile.DateFormats)
            {
                if (DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    return true;
                }
            }

            date = default;
            return false;
        }

        // Strict on purpose: with a decimal comma, a dot is only allowed as the thousands separator, and the other way
        // round. "1.250,00" read with the wrong separators fails here instead of becoming 1.25.
        private bool TryAmount(string text, out decimal amount, out string problem)
        {
            string normal = Profile.ThousandsSeparator is { Length: > 0 } thousands ? text.Replace(thousands, "") : text;
            char other = Profile.DecimalSeparator == "," ? '.' : ',';
            if (normal.Contains(other))
            {
                amount = 0;
                problem = $"'{text}' has a '{other}' that is neither the decimal nor the thousands separator";
                return false;
            }

            normal = normal.Replace(Profile.DecimalSeparator, ".");
            if (decimal.TryParse(normal, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
            {
                problem = "";
                return true;
            }

            problem = $"'{text}' is not an amount";
            return false;
        }
    }
}
