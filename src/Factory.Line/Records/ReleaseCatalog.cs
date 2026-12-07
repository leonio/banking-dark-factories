using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Factory.Profiles;

namespace Factory.Line.Records;

/// <summary>
/// The released profiles, as the release station published them: the customers' end of the line.
/// </summary>
/// <remarks>
/// <para>
/// A release is used, not reviewed. People at this end download a profile to deploy it, or run it on a statement to
/// see what it imports; nobody edits it. If it gets something wrong, the fix goes into the work order, the prompts or
/// the tests, and the line runs again.
/// </para>
/// <code>
/// releases/&lt;bank&gt;/latest.json            which release is current
/// releases/&lt;bank&gt;/&lt;run&gt;/profile.json     the product
/// releases/&lt;bank&gt;/&lt;run&gt;/release.json     what accepted it, and when
/// </code>
/// </remarks>
/// <param name="options">Where the releases are.</param>
public sealed class ReleaseCatalog(FactoryOptions options)
{
    /// <summary>
    /// The current release of every bank that has one, in bank order.
    /// </summary>
    public IReadOnlyList<Release> Current()
    {
        if (!Directory.Exists(options.Releases))
        {
            return [];
        }

        List<Release> releases = [];
        foreach (string bankFolder in Directory.EnumerateDirectories(options.Releases).Order(StringComparer.Ordinal))
        {
            string pointerPath = Path.Combine(bankFolder, "latest.json");
            if (!File.Exists(pointerPath))
            {
                continue;
            }

            ReleasePointer pointer = Read(pointerPath, LineJson.Default.ReleasePointer);
            string releaseFolder = Path.Combine(bankFolder, pointer.RunId);
            ReleaseManifest manifest =
                Read(Path.Combine(releaseFolder, "release.json"), LineJson.Default.ReleaseManifest);
            releases.Add(new Release(manifest, Path.Combine(releaseFolder, "profile.json")));
        }

        return releases;
    }

    /// <summary>
    /// Where a released profile is on disk, or <see langword="null"/> when there is no such release.
    /// </summary>
    /// <remarks>
    /// The bank and run id come from a URL, so only ids that are safe as folder names are looked up: lower-case
    /// letters, digits and dashes. Nothing else can reach outside the releases folder.
    /// </remarks>
    public string? ProfilePath(string bank, string runId)
    {
        if (!IsSafeId(bank) || !IsSafeId(runId))
        {
            return null;
        }

        string path = Path.Combine(options.Releases, bank, runId, "profile.json");
        return File.Exists(path) ? path : null;
    }

    private static bool IsSafeId(string id) =>
        id is { Length: > 0 and <= 100 } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    private static T Read<T>(string path, JsonTypeInfo<T> type)
    {
        using FileStream json = File.OpenRead(path);
        return JsonSerializer.Deserialize(json, type) ?? throw new InvalidDataException($"{path} is empty.");
    }
}

/// <summary>
/// One released profile.
/// </summary>
/// <param name="Manifest">What the release station recorded: the run, the bank, when, the hash, the verdict.</param>
/// <param name="ProfilePath">Where the profile is on disk.</param>
public sealed record Release(ReleaseManifest Manifest, string ProfilePath)
{
    /// <summary>
    /// The bank.
    /// </summary>
    public string Bank => Manifest.Bank;

    /// <summary>
    /// The released profile, ready for the engine.
    /// </summary>
    public ImportProfile LoadProfile()
    {
        string json = File.ReadAllText(ProfilePath);
        return ImportProfile.TryParse(json, out ImportProfile? profile, out IReadOnlyList<string> problems)
            ? profile
            : throw new InvalidDataException($"The released profile {ProfilePath} is invalid: {problems[0]}");
    }
}
