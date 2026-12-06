using System.Security.Cryptography;
using System.Text;
using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The verifier team's instruments: per bank, a reference profile, a holdout set and a field set.
/// </summary>
/// <remarks>
/// <para>
/// Read from disk on every use. The folder is the team's source of truth: when they add a case, the next submission
/// is judged with it and calibration runs again (see <see cref="Fingerprint"/>). No restart, no redeploy.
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
    /// <summary>
    /// The banks that have a reference profile.
    /// </summary>
    public IReadOnlyList<string> Banks() =>
        Directory.Exists(options.Instruments)
            ? [.. Directory.EnumerateDirectories(options.Instruments)
                .Where(dir => File.Exists(Path.Combine(dir, "reference-profile.json")))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// A bank id is lower case letters, digits and dashes: safe to use as a folder name.
    /// </summary>
    public static bool IsValidBankId(string? bank) =>
        bank is { Length: > 0 and <= 64 } && bank.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// The bank's holdout set: hidden from the line, which only ever learns counts and tags.
    /// </summary>
    public IReadOnlyList<TestCase> Holdout(string bank) => TestCase.LoadFolder(Path.Combine(options.Instruments, bank, "holdout"));

    /// <summary>
    /// The bank's field set: next month's exports, used once after release.
    /// </summary>
    public IReadOnlyList<TestCase> Field(string bank) => TestCase.LoadFolder(Path.Combine(options.Instruments, bank, "field"));

    /// <summary>
    /// The bank's reference profile, written by the verifier team. Calibration checks it passes the holdout.
    /// </summary>
    public ImportProfile? Reference(string bank, out IReadOnlyList<string> problems)
    {
        string path = Path.Combine(options.Instruments, bank, "reference-profile.json");
        ImportProfile.TryParse(File.ReadAllText(path), out ImportProfile? profile, out problems);
        return profile;
    }

    /// <summary>
    /// A hash over every instrument file's name and bytes. When it changes, the gauge must be calibrated again.
    /// </summary>
    public string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (Directory.Exists(options.Instruments))
        {
            foreach (string file in Directory.EnumerateFiles(options.Instruments, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(options.Instruments, file).Replace('\\', '/') + "\n"));
                hash.AppendData(File.ReadAllBytes(file));
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }
}
