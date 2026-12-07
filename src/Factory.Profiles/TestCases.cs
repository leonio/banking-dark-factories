using System.Text.Json;

namespace Factory.Profiles;

/// <summary>
/// One test file: a bank export and what it must import as.
/// </summary>
/// <remarks>
/// On disk a case is two files side by side: <c>name.csv</c> and <c>name.expected.json</c>. The same format serves all
/// three sets: the analyst's samples (dev), the verifier's holdout, and the field set.
/// </remarks>
/// <param name="Name">The file name without extension.</param>
/// <param name="Csv">The export, as text.</param>
/// <param name="Expected">What it must import as.</param>
public sealed record TestCase(string Name, string Csv, ExpectedImport Expected)
{
    /// <summary>
    /// What the case exercises, for example <c>dates</c> or <c>thousands</c>. Tags are what the line is told about a
    /// failed holdout case; names and contents never are.
    /// </summary>
    public IReadOnlyList<string> Tags => Expected.Tags;

    /// <summary>
    /// Loads every case in <paramref name="folder"/>, by name. A missing folder is an empty set.
    /// </summary>
    public static IReadOnlyList<TestCase> LoadFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(folder, "*.csv").Order(StringComparer.Ordinal).Select(Load)];
    }

    // A case is the export plus the expected statement next to it: aster.csv and aster.expected.json.
    private static TestCase Load(string csvPath)
    {
        string expectedPath = Path.ChangeExtension(csvPath, ".expected.json");
        using FileStream expectedJson = File.OpenRead(expectedPath);
        ExpectedImport expected = JsonSerializer.Deserialize(expectedJson, ProfileJson.Default.ExpectedImport)
            ?? throw new InvalidDataException($"{expectedPath} is empty.");

        return new TestCase(Path.GetFileNameWithoutExtension(csvPath), File.ReadAllText(csvPath), expected);
    }
}

/// <summary>
/// The <c>.expected.json</c> half of a test case.
/// </summary>
/// <param name="Tags">What the case exercises.</param>
/// <param name="Note">Why the case exists, for the people who own it.</param>
/// <param name="Reject">True when the file must be refused, for example because a row is corrupt.</param>
/// <param name="Transactions">The transactions it must import as, when it is not refused.</param>
public sealed record ExpectedImport(
    IReadOnlyList<string> Tags,
    string Note,
    bool Reject,
    IReadOnlyList<Transaction> Transactions);
