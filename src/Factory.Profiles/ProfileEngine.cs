using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Factory.Profiles;

/// <summary>
/// Applies an <see cref="ImportProfile"/> to a CSV export: the fixed, trusted machine the factory's product runs on.
/// </summary>
/// <remarks>
/// <para>
/// Hand-written and owned by people, like a machine tool on a real factory floor. The factory tunes it by writing a
/// profile; it never rebuilds it. That is what lets both the line and the verifier run a candidate safely: the worst a
/// bad profile can do is read a file wrongly.
/// </para>
/// <para>
/// Deliberately literal. The date formats are tried in the order given, a row that cannot be read is handled exactly
/// as <see cref="ImportProfile.OnBadRow"/> says, and nothing is guessed. If a profile is wrong, the engine is wrong in
/// the same way every time, which is what lets a test set catch it.
/// </para>
/// <para>
/// The file is walked line by line with <see cref="MemoryExtensions.EnumerateLines(ReadOnlySpan{char})"/>, which
/// recognises every kind of line ending and slices the text in place instead of copying it into an array of lines.
/// </para>
/// </remarks>
public static class ProfileEngine
{
    /// <summary>
    /// Reads <paramref name="csv"/> with <paramref name="profile"/>.
    /// </summary>
    public static ImportResult Import(ImportProfile profile, string csv)
    {
        char delimiter = profile.DelimiterChar;
        SpanLineEnumerator lines = csv.AsSpan().EnumerateLines();

        // Move to the header line. Anything above it is the bank's own preamble: account details, a title, a period.
        for (int line = 1; line <= profile.HeaderLine; line++)
        {
            if (!lines.MoveNext())
            {
                return ImportResult.Refused(
                    $"the file ends before line {profile.HeaderLine}, where the header should be");
            }
        }

        // Columns are found by header name, not position: a bank that adds or reorders columns still reads.
        string[] header = Split(lines.Current, delimiter);
        if (RowReader.Create(profile, header, out string? missing) is not { } reader)
        {
            return ImportResult.Refused($"the header has no column '{missing}' (it has: {string.Join(", ", header)})");
        }

        List<Transaction> transactions = [];
        int lineNumber = profile.HeaderLine;
        while (lines.MoveNext())
        {
            lineNumber++;
            if (lines.Current.IsWhiteSpace())
            {
                continue;
            }

            string[] fields = Split(lines.Current, delimiter);
            if (StartsWithAny(reader.Description(fields), profile.SkipRowsStartingWith))
            {
                continue;
            }

            if (reader.TryRead(fields, out Transaction? transaction, out string problem))
            {
                transactions.Add(transaction);
            }
            else if (profile.OnBadRow != BadRow.Skip)
            {
                return ImportResult.Refused($"line {lineNumber}: {problem}");
            }
        }

        return ImportResult.Read(transactions);
    }

    /// <summary>
    /// Splits one line into trimmed fields. Double quotes protect delimiters inside a field; <c>""</c> is a quote.
    /// </summary>
    public static string[] Split(ReadOnlySpan<char> line, char delimiter)
    {
        List<string> fields = [];
        var field = new StringBuilder(line.Length);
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

    private static bool StartsWithAny(string text, IReadOnlyList<string> prefixes)
    {
        foreach (string prefix in prefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads rows once the header has said which column is which. A column the profile does not use is -1.
    /// </summary>
    private sealed class RowReader
    {
        private readonly ImportProfile _profile;
        private readonly int _date;
        private readonly int _description;
        private readonly int _amount;
        private readonly int _debit;
        private readonly int _credit;

        private RowReader(ImportProfile profile, string[] header)
        {
            _profile = profile;
            _date = Find(header, profile.Columns.Date);
            _description = Find(header, profile.Columns.Description);
            _amount = Find(header, profile.Columns.Amount);
            _debit = Find(header, profile.Columns.Debit);
            _credit = Find(header, profile.Columns.Credit);
        }

        /// <summary>
        /// A reader for <paramref name="header"/>, or <see langword="null"/> with the first column the profile names
        /// that the header does not have.
        /// </summary>
        public static RowReader? Create(ImportProfile profile, string[] header, out string? missing)
        {
            ProfileColumns columns = profile.Columns;
            string?[] named = [columns.Date, columns.Description, columns.Amount, columns.Debit, columns.Credit];
            missing = named.FirstOrDefault(name => name is not null && Find(header, name) < 0);
            return missing is null ? new RowReader(profile, header) : null;
        }

        /// <summary>
        /// The row's description, or empty when the row is too short to have one.
        /// </summary>
        public string Description(string[] fields) => Field(fields, _description);

        /// <summary>
        /// Reads one row into a transaction, or says why it cannot.
        /// </summary>
        public bool TryRead(
            string[] fields,
            [NotNullWhen(true)] out Transaction? transaction,
            out string problem)
        {
            transaction = null;

            string dateText = Field(fields, _date);
            if (!TryDate(dateText, out DateOnly date))
            {
                problem = $"'{dateText}' is not a date in {string.Join(" or ", _profile.DateFormats)}";
                return false;
            }

            if (!TryAmountOf(fields, out decimal amount, out problem))
            {
                return false;
            }

            transaction = new Transaction(date, amount, Description(fields));
            return true;
        }

        // One signed column, or separate money-out and money-in columns of which exactly one is filled.
        private bool TryAmountOf(string[] fields, out decimal amount, out string problem)
        {
            if (_amount >= 0)
            {
                return TryAmount(Field(fields, _amount), out amount, out problem);
            }

            string debit = Field(fields, _debit);
            string credit = Field(fields, _credit);
            bool hasDebit = debit.Length > 0;
            bool hasCredit = credit.Length > 0;
            if (hasDebit == hasCredit)
            {
                amount = 0;
                problem = "exactly one of the money-out and money-in columns must be filled";
                return false;
            }

            if (!TryAmount(hasDebit ? debit : credit, out decimal value, out problem))
            {
                amount = 0;
                return false;
            }

            amount = hasDebit ? -Math.Abs(value) : Math.Abs(value);
            return true;
        }

        // The formats are tried in the order the profile lists them, and the first that parses wins. A profile that
        // lists both orders "to be safe" gets exactly what it asked for.
        private bool TryDate(string text, out DateOnly date)
        {
            foreach (string format in _profile.DateFormats)
            {
                if (DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    return true;
                }
            }

            date = default;
            return false;
        }

        // Strict on purpose: with a decimal comma, a dot is allowed only as the thousands separator, and the other way
        // round. "1.250,00" read with the wrong separators fails here instead of quietly becoming 1.25.
        private bool TryAmount(string text, out decimal amount, out string problem)
        {
            string normal = _profile.ThousandsSeparator is { Length: > 0 } thousands
                ? text.Replace(thousands, "", StringComparison.Ordinal)
                : text;

            char other = _profile.DecimalSeparator == "," ? '.' : ',';
            if (normal.Contains(other))
            {
                amount = 0;
                problem = $"'{text}' has a '{other}' that is neither the decimal nor the thousands separator";
                return false;
            }

            normal = normal.Replace(_profile.DecimalSeparator, ".", StringComparison.Ordinal);
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (decimal.TryParse(normal, style, CultureInfo.InvariantCulture, out amount))
            {
                problem = "";
                return true;
            }

            problem = $"'{text}' is not an amount";
            return false;
        }

        private static string Field(string[] fields, int index) =>
            index >= 0 && index < fields.Length ? fields[index] : "";

        private static int Find(string[] header, string? name) => name is null
            ? -1
            : Array.FindIndex(header, column => column.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
