using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The verifier team's instruments: per bank, a reference profile, a holdout set and a field set.
/// </summary>
/// <remarks>
/// <para>
/// Read from disk on every use. The folder is the team's source of truth: when they add a case, the next submission is
/// judged with it and calibration runs again (see <see cref="Fingerprint"/>). No restart, no redeploy.
/// </para>
/// <code>
/// instruments/
///   dogwood-credit/
///     reference-profile.json    a profile the verifier team wrote by hand; it must pass the holdout
///     holdout/*.csv + *.expected.json
///     field/*.csv + *.expected.json
/// </code>
/// </remarks>
/// <param name="options">Where the instruments are.</param>
public sealed class Instruments(VerifierOptions options)
{
    private const string ReferenceFile = "reference-profile.json";

    /// <summary>
    /// The banks that have a reference profile.
    /// </summary>
    public IReadOnlyList<string> Banks()
    {
        if (!Directory.Exists(options.Instruments))
        {
            return [];
        }

        return
        [
            .. Directory.EnumerateDirectories(options.Instruments)
                .Where(folder => File.Exists(Path.Combine(folder, ReferenceFile)))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// A bank id is lower-case letters, digits and dashes: safe to use as a folder name.
    /// </summary>
    public static bool IsValidBankId(string? bank) =>
        bank is { Length: > 0 and <= 64 }
        && bank.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// The bank's holdout set: hidden from the line, which only ever learns counts and tags.
    /// </summary>
    public IReadOnlyList<TestCase> Holdout(string bank) => Cases(bank, "holdout");

    /// <summary>
    /// The bank's field set: next month's exports, used once after release.
    /// </summary>
    public IReadOnlyList<TestCase> Field(string bank) => Cases(bank, "field");

    /// <summary>
    /// The bank's reference profile, written by the verifier team. Calibration checks it passes the holdout.
    /// </summary>
    public ImportProfile? Reference(string bank, out IReadOnlyList<string> problems)
    {
        string json = File.ReadAllText(Path.Combine(options.Instruments, bank, ReferenceFile));
        ImportProfile.TryParse(json, out ImportProfile? profile, out problems);
        return profile;
    }

    /// <summary>
    /// A short hash of the instruments as they are now. When it changes, the gauge must be calibrated again.
    /// </summary>
    /// <remarks>
    /// It covers every file's path, size and last write time rather than its contents: enough to notice a case added,
    /// removed or edited, without reading every file each time a submission arrives.
    /// </remarks>
    public string Fingerprint()
    {
        var root = new DirectoryInfo(options.Instruments);
        if (!root.Exists)
        {
            return "none";
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        IEnumerable<FileInfo> files = root
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(file => file.FullName, StringComparer.Ordinal);

        foreach (FileInfo file in files)
        {
            string path = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
            string entry = string.Create(
                CultureInfo.InvariantCulture, $"{path}\t{file.Length}\t{file.LastWriteTimeUtc.Ticks}\n");
            hash.AppendData(Encoding.UTF8.GetBytes(entry));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }

    private IReadOnlyList<TestCase> Cases(string bank, string set) =>
        TestCase.LoadFolder(Path.Combine(options.Instruments, bank, set));
}
