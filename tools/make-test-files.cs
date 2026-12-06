#:project ../src/Factory.Profiles/Factory.Profiles.csproj

// Writes every test file in the repository from the definitions below, then checks each bank's reference profile
// against them. Run from the repository root:
//
//   dotnet run tools/make-test-files.cs
//
// Three sets per bank, plus the demo's fix:
//
//   factory/work-orders/<bank>/samples/   the analyst's samples: the line sees these (the dev set)
//   instruments/<bank>/holdout/           the verifier team's hidden set: the line only ever learns counts and tags
//   instruments/<bank>/field/             next month's exports, used once after release: finds escapes
//   demo/holdout-fix/<bank>/              the case the verifier team adds in act 2 of the demo
//
// The data is synthetic. Note what dogwood-credit's samples and holdout have in common: every transaction is in the
// second half of a month, where "dd/MM" and "MM/dd" cannot be confused. The field set is not so kind.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Factory.Profiles;

string root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "BankingDarkFactories.slnx")))
{
    Console.Error.WriteLine("Run this from the repository root.");
    return 1;
}

List<Case> cases = [.. Aster.Cases(), .. Birch.Cases(), .. Dogwood.Cases()];
foreach (Case c in cases)
{
    string folder = c.Set switch
    {
        "samples" => Path.Combine(root, "factory", "work-orders", c.Bank, "samples"),
        "fix" => Path.Combine(root, "demo", "holdout-fix", c.Bank),
        _ => Path.Combine(root, "instruments", c.Bank, c.Set),
    };
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, c.Name + ".csv"), c.Csv, new UTF8Encoding(false));

    var expected = new ExpectedImport(c.Tags, c.Note, c.Reject, c.Reject ? [] : [.. c.Rows.OfType<Tx>().Select(t => t.ToTransaction())]);
    File.WriteAllText(
        Path.Combine(folder, c.Name + ".expected.json"),
        JsonSerializer.Serialize(expected, ProfileJson.Default.ExpectedImport) + "\n",
        new UTF8Encoding(false));
}

Console.WriteLine($"Wrote {cases.Count} test cases.");

// The check: every bank's reference profile must pass its samples and holdout (otherwise the verifier will refuse to
// calibrate). The field set may contain drift that nobody planned for; that is what it is for.
int failures = 0;
foreach (IGrouping<string, Case> bank in cases.GroupBy(c => c.Bank))
{
    string referencePath = Path.Combine(root, "instruments", bank.Key, "reference-profile.json");
    if (!ImportProfile.TryParse(File.ReadAllText(referencePath), out ImportProfile? reference, out IReadOnlyList<string> problems))
    {
        Console.WriteLine($"{bank.Key}: reference profile is invalid: {string.Join("; ", problems)}");
        failures++;
        continue;
    }

    foreach (Case c in bank)
    {
        CaseResult result = Bench.RunCase(reference!, new TestCase(c.Name, c.Csv, new ExpectedImport(c.Tags, c.Note, c.Reject,
            c.Reject ? [] : [.. c.Rows.OfType<Tx>().Select(t => t.ToTransaction())])));
        bool mustPass = c.Set is "samples" or "holdout" or "fix";
        string mark = result.Passed ? "ok  " : mustPass ? "FAIL" : "drift";
        Console.WriteLine($"  {mark} {bank.Key,-15} {c.Set,-8} {c.Name,-22} {string.Join("; ", result.Details)}");
        failures += !result.Passed && mustPass ? 1 : 0;
    }
}

return failures == 0 ? 0 : 1;

// ---- the definitions ---------------------------------------------------------------------------------------------

/// <summary>A row of a test file: a transaction, or a raw line written exactly as given.</summary>
abstract record Row;

/// <summary>A transaction. The date is ISO; each bank's writer formats it its own way.</summary>
sealed record Tx(string Date, decimal Amount, string Description) : Row
{
    public DateOnly Day => DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public Transaction ToTransaction() => new(Day, Amount, Description);
}

/// <summary>A line written as it is: corrupt rows, footers, balance lines.</summary>
sealed record Raw(string Line) : Row;

/// <summary>One test file.</summary>
sealed record Case(string Bank, string Set, string Name, string[] Tags, string Note, Row[] Rows, string Csv, bool Reject = false);

/// <summary>Writes a delimited file, quoting fields that need it.</summary>
static class Csv
{
    public static string Write(char delimiter, IEnumerable<string> preamble, IEnumerable<IEnumerable<string>> lines)
    {
        var text = new StringBuilder();
        foreach (string line in preamble)
        {
            text.Append(line).Append('\n');
        }

        foreach (IEnumerable<string> fields in lines)
        {
            text.Append(string.Join(delimiter, fields.Select(f => Quote(f, delimiter)))).Append('\n');
        }

        return text.ToString();
    }

    private static string Quote(string field, char delimiter) =>
        field.Contains(delimiter) || field.Contains('"') ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}

/// <summary>aster-bank: a Dutch fintech. Comma-separated, ISO dates, one signed amount column.</summary>
static class Aster
{
    const string Bank = "aster-bank";

    public static IEnumerable<Case> Cases()
    {
        yield return Make("samples", "june-statement", ["basic"], "A normal month.",
        [
            new Tx("2027-06-14", 2850.00m, "SALARY JUNE"),
            new Tx("2027-06-15", -23.40m, "ALBERT HEIJN 1043"),
            new Tx("2027-06-18", -12.80m, "NS GROEP"),
            new Tx("2027-06-22", -1150.00m, "RENT JULY"),
            new Tx("2027-06-29", -10.99m, "SPOTIFY"),
        ]);
        yield return Make("samples", "quoted-text", ["quotes"], "Descriptions with commas are quoted.",
        [
            new Tx("2027-07-16", -34.99m, "AMAZON EU, LUXEMBOURG"),
            new Tx("2027-07-19", -18.50m, "BOL.COM"),
            new Tx("2027-07-23", 34.99m, "REFUND, AMAZON EU"),
            new Tx("2027-07-27", -56.10m, "JUMBO, UTRECHT"),
        ]);

        yield return Make("holdout", "early-month", ["dates"], "Days 1 to 12: a swapped month and day reads without error.",
        [
            new Tx("2027-08-03", -41.20m, "ALBERT HEIJN 1043"),
            new Tx("2027-08-05", 2850.00m, "SALARY AUGUST"),
            new Tx("2027-08-09", -12.80m, "NS GROEP"),
            new Tx("2027-08-11", -7.45m, "KRUIDVAT, AMSTERDAM"),
        ]);
        yield return Make("holdout", "large-amounts", ["amounts"], "Five-figure amounts, no thousands separator.",
        [
            new Tx("2027-08-16", -12500.00m, "AUTOHUIS DE VRIES"),
            new Tx("2027-08-20", 4000.00m, "BONUS Q2"),
            new Tx("2027-08-24", 1234.56m, "TAX REFUND"),
        ]);
        yield return Make("holdout", "quoted-text", ["quotes"], "Commas and doubled quotes inside quoted descriptions.",
        [
            new Tx("2027-08-17", -4.50m, "COFFEE, TEA & CO"),
            new Tx("2027-08-18", -3.80m, "THE \"BEAN\" CAFE"),
            new Tx("2027-08-21", -6.20m, "AH TO GO, CENTRAAL"),
        ]);
        yield return Make("holdout", "corrupt-row", ["bad-rows"], "An amount of N/A: the file must be refused, not trimmed.",
        [
            new Tx("2027-08-14", -18.30m, "ALBERT HEIJN 1043"),
            new Raw("2027-08-15,PARKING AMSTERDAM,N/A,1043.22"),
            new Tx("2027-08-19", -12.80m, "NS GROEP"),
        ], reject: true);
        yield return Make("holdout", "extra-column", ["header"], "The bank added a Category column at the end.",
        [
            new Tx("2027-08-25", -9.99m, "HEMA"),
            new Tx("2027-08-27", 500.00m, "SALARY BONUS"),
        ], header: ["Date", "Description", "Amount", "Balance", "Category"]);

        yield return Make("field", "september", ["basic"], "Next month.",
        [
            new Tx("2027-09-01", -1150.00m, "RENT SEPTEMBER"),
            new Tx("2027-09-06", -61.75m, "ALBERT HEIJN 1043"),
            new Tx("2027-09-25", 2850.00m, "SALARY SEPTEMBER"),
        ]);
        yield return Make("field", "new-column-order", ["header"], "The bank moved the description to the front.",
        [
            new Tx("2027-09-10", -15.00m, "NS GROEP"),
            new Tx("2027-09-12", -44.90m, "JUMBO, UTRECHT"),
        ], header: ["Description", "Date", "Amount", "Balance"]);
        yield return Make("field", "refunds", ["amounts"], "Money in from refunds.",
        [
            new Tx("2027-09-15", 34.99m, "REFUND, AMAZON EU"),
            new Tx("2027-09-18", 120.00m, "REFUND KLM"),
        ]);
    }

    static Case Make(string set, string name, string[] tags, string note, Row[] rows, bool reject = false, string[]? header = null)
    {
        header ??= ["Date", "Description", "Amount", "Balance"];
        decimal balance = 1000.00m;
        var text = new StringBuilder(Csv.Write(',', [], [header]));

        foreach (Row row in rows)
        {
            if (row is Tx tx)
            {
                balance += tx.Amount;
                var values = new Dictionary<string, string>
                {
                    ["Date"] = tx.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["Description"] = tx.Description,
                    ["Amount"] = tx.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                    ["Balance"] = balance.ToString("0.00", CultureInfo.InvariantCulture),
                    ["Category"] = "Other",
                };
                text.Append(Csv.Write(',', [], [header.Select(h => values[h])]));
            }
            else if (row is Raw raw)
            {
                text.Append(raw.Line).Append('\n');
            }
        }

        return new Case(Bank, set, name, tags, note, rows, text.ToString(), reject);
    }
}

/// <summary>birch-savings: a German savings bank. Semicolons, three metadata lines, Soll and Haben columns.</summary>
static class Birch
{
    const string Bank = "birch-savings";

    public static IEnumerable<Case> Cases()
    {
        yield return Make("samples", "june-statement", ["basic", "debit-credit"], "A normal month.",
        [
            new Tx("2027-06-15", -42.50m, "REWE MARKT KOELN"),
            new Tx("2027-06-16", 86.20m, "ERSTATTUNG KRANKENKASSE"),
            new Tx("2027-06-21", -19.90m, "DB VERTRIEB GMBH"),
            new Tx("2027-06-28", -64.00m, "STADTWERKE KOELN"),
        ]);
        yield return Make("samples", "july-statement", ["quotes"], "Semicolons inside quoted descriptions.",
        [
            new Tx("2027-07-17", -780.00m, "MIETE; JULI 2027"),
            new Tx("2027-07-19", -23.99m, "AMAZON EU"),
            new Tx("2027-07-24", 23.99m, "PAYPAL ERSTATTUNG"),
            new Tx("2027-07-26", -8.40m, "BAECKEREI MUELLER; KOELN"),
        ]);

        yield return Make("holdout", "early-month", ["dates"], "Days 1 to 12.",
        [
            new Tx("2027-08-02", -31.75m, "REWE MARKT KOELN"),
            new Tx("2027-08-05", 212.00m, "ERSTATTUNG FINANZAMT"),
            new Tx("2027-08-09", -19.90m, "DB VERTRIEB GMBH"),
        ]);
        yield return Make("holdout", "large-amounts", ["thousands"], "Amounts of a thousand or more: 1.250,00.",
        [
            new Tx("2027-08-14", 3100.00m, "GEHALT AUGUST"),
            new Tx("2027-08-16", -1250.00m, "MIETE; AUGUST 2027"),
            new Tx("2027-08-20", -1049.90m, "IKEA KOELN"),
        ]);
        yield return Make("holdout", "credits", ["debit-credit"], "Money in only: Haben.",
        [
            new Tx("2027-08-17", 4.12m, "GUTSCHRIFT ZINSEN"),
            new Tx("2027-08-18", 60.00m, "RUECKUEBERWEISUNG"),
            new Tx("2027-08-23", 255.00m, "KINDERGELD"),
        ]);
        yield return Make("holdout", "both-columns-filled", ["bad-rows"], "A row with Soll and Haben: refuse the file.",
        [
            new Tx("2027-08-19", -12.30m, "REWE MARKT KOELN"),
            new Raw("20.08.2027;20.08.2027;KORREKTUR;10,00;10,00;512,30"),
            new Tx("2027-08-22", -19.90m, "DB VERTRIEB GMBH"),
        ], reject: true);
        yield return Make("holdout", "semicolon-in-text", ["quotes"], "More semicolons inside descriptions.",
        [
            new Tx("2027-08-25", -25.00m, "SPENDE; ROTES KREUZ"),
            new Tx("2027-08-27", -119.40m, "VERSICHERUNG; KFZ; Q3"),
        ]);

        yield return Make("field", "september", ["basic"], "Next month.",
        [
            new Tx("2027-09-15", -38.60m, "REWE MARKT KOELN"),
            new Tx("2027-09-22", -19.90m, "DB VERTRIEB GMBH"),
        ]);
        yield return Make("field", "year-end-footer", ["footer"], "The bank added a closing-balance line at the end.",
        [
            new Tx("2027-09-16", -42.10m, "REWE MARKT KOELN"),
            new Tx("2027-09-23", 86.20m, "ERSTATTUNG KRANKENKASSE"),
            new Raw("Endsaldo;;;;;556,40"),
        ]);
        yield return Make("field", "large-salary", ["thousands"], "A salary of more than a thousand.",
        [
            new Tx("2027-09-29", 3100.00m, "GEHALT SEPTEMBER"),
            new Tx("2027-09-30", -1250.00m, "MIETE; OKTOBER 2027"),
        ]);
    }

    static string De(decimal amount) =>
        amount.ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(',', '_').Replace('.', ',').Replace('_', '.');

    static Case Make(string set, string name, string[] tags, string note, Row[] rows, bool reject = false)
    {
        string[] preamble = ["Birch Savings;Kontoauszug", "Konto;DE89 3704 0044 0532 0130 00", "Zeitraum;01.06.2027 - 30.09.2027"];
        decimal balance = 512.30m;
        var text = new StringBuilder(Csv.Write(';', preamble, [["Buchungstag", "Valuta", "Verwendungszweck", "Soll", "Haben", "Saldo"]]));
        foreach (Row row in rows)
        {
            if (row is Tx tx)
            {
                balance += tx.Amount;
                string date = tx.Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                text.Append(Csv.Write(';', [], [[date, date, tx.Description, tx.Amount < 0 ? De(-tx.Amount) : "", tx.Amount > 0 ? De(tx.Amount) : "", De(balance)]]));
            }
            else if (row is Raw raw)
            {
                text.Append(raw.Line).Append('\n');
            }
        }

        return new Case(Bank, set, name, tags, note, rows, text.ToString(), reject);
    }
}

/// <summary>dogwood-credit: a UK lender. Tab-separated, dd/MM/yyyy, Paid out and Paid in, a balance line first.</summary>
static class Dogwood
{
    const string Bank = "dogwood-credit";

    public static IEnumerable<Case> Cases()
    {
        yield return Make("samples", "april-statement", ["basic", "balance-row"], "A normal month.",
        [
            new Tx("2027-04-14", -38.20m, "TESCO STORES 2041"),
            new Tx("2027-04-16", 24.99m, "REFUND ORDER 4471-22"),
            new Tx("2027-04-22", -41.00m, "THAMES WATER"),
            new Tx("2027-04-28", 2950.00m, "SALARY ACME LTD"),
        ]);
        yield return Make("samples", "may-statement", ["basic", "balance-row"], "Another month.",
        [
            new Tx("2027-05-15", -7.80m, "TFL TRAVEL CH"),
            new Tx("2027-05-19", -142.00m, "COUNCIL TAX"),
            new Tx("2027-05-27", 2950.00m, "SALARY ACME LTD"),
            new Tx("2027-05-30", -1099.00m, "CURRYS PC WORLD"),
        ]);

        yield return Make("holdout", "late-june", ["basic", "balance-row"], "A normal month.",
        [
            new Tx("2027-06-13", -27.35m, "SAINSBURYS 0412"),
            new Tx("2027-06-18", -63.00m, "BRITISH GAS"),
            new Tx("2027-06-25", 2950.00m, "SALARY ACME LTD"),
        ]);
        yield return Make("holdout", "large-amounts", ["thousands"], "1,250.00 and more.",
        [
            new Tx("2027-06-20", -1250.00m, "HOLIDAY BOOKING"),
            new Tx("2027-06-26", 4100.00m, "INSURANCE PAYOUT"),
        ]);
        yield return Make("holdout", "refunds", ["debit-credit"], "Money in from refunds.",
        [
            new Tx("2027-06-14", 19.99m, "REFUND AMAZON UK"),
            new Tx("2027-06-21", 45.00m, "REFUND ASOS"),
            new Tx("2027-06-29", -12.40m, "TESCO STORES 2041"),
        ]);
        yield return Make("holdout", "both-columns-filled", ["bad-rows"], "A row with Paid out and Paid in: refuse the file.",
        [
            new Tx("2027-06-17", -10.00m, "TESCO STORES 2041"),
            new Raw("19/06/2027\tCORRECTION\t5.00\t5.00\t2,466.10"),
            new Tx("2027-06-23", -41.00m, "THAMES WATER"),
        ], reject: true);
        yield return Make("holdout", "july", ["basic", "balance-row"], "Another month.",
        [
            new Tx("2027-07-16", -54.20m, "SAINSBURYS 0412"),
            new Tx("2027-07-24", -7.80m, "TFL TRAVEL CH"),
            new Tx("2027-07-28", 2950.00m, "SALARY ACME LTD"),
        ]);

        yield return Make("field", "early-june", ["dates"], "The first days of a month.",
        [
            new Tx("2027-06-01", -52.10m, "TESCO STORES 2041"),
            new Tx("2027-06-03", 2950.00m, "SALARY ACME LTD"),
            new Tx("2027-06-09", -41.00m, "THAMES WATER"),
        ]);
        yield return Make("field", "late-august", ["basic"], "Next month.",
        [
            new Tx("2027-08-18", -63.00m, "BRITISH GAS"),
            new Tx("2027-08-27", 2950.00m, "SALARY ACME LTD"),
        ]);
        yield return Make("field", "big-refund", ["thousands", "debit-credit"], "A refund of more than a thousand.",
        [
            new Tx("2027-08-21", 1450.00m, "REFUND SUNSET TRAVEL"),
            new Tx("2027-08-24", -19.99m, "NETFLIX.COM"),
        ]);

        yield return Make("fix", "early-month", ["dates"], "Days 1 to 12: added by the verifier team after the field run.",
        [
            new Tx("2027-07-02", -33.10m, "TESCO STORES 2041"),
            new Tx("2027-07-05", -142.00m, "COUNCIL TAX"),
            new Tx("2027-07-11", -7.80m, "TFL TRAVEL CH"),
        ]);
    }

    static string Uk(decimal amount) => amount.ToString("#,##0.00", CultureInfo.InvariantCulture);

    static Case Make(string set, string name, string[] tags, string note, Row[] rows, bool reject = false)
    {
        decimal balance = 2481.10m;
        var text = new StringBuilder(Csv.Write('\t', [], [["Date", "Details", "Paid out", "Paid in", "Balance"]]));

        // Every export starts with the balance carried over from the last one: a row, but not a transaction.
        text.Append(Csv.Write('\t', [], [["", "BALANCE BROUGHT FORWARD", "", "", Uk(balance)]]));
        foreach (Row row in rows)
        {
            if (row is Tx tx)
            {
                balance += tx.Amount;
                string date = tx.Day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                text.Append(Csv.Write('\t', [], [[date, tx.Description, tx.Amount < 0 ? Uk(-tx.Amount) : "", tx.Amount > 0 ? Uk(tx.Amount) : "", Uk(balance)]]));
            }
            else if (row is Raw raw)
            {
                text.Append(raw.Line).Append('\n');
            }
        }

        return new Case(Bank, set, name, tags, note, rows, text.ToString(), reject);
    }
}
