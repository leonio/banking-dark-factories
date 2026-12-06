namespace Factory.Profiles;

/// <summary>
/// Finds folders in the repository, so <c>dotnet run</c> works without configuring any paths.
/// </summary>
/// <remarks>
/// In Docker every path is configured explicitly; this is only the fallback for running from a checkout.
/// </remarks>
public static class RepoPaths
{
    private const string Marker = "BankingDarkFactories.slnx";

    /// <summary>
    /// The repository root: the nearest folder above the running program that holds the solution file.
    /// </summary>
    public static string Root { get; } = Find();

    /// <summary>
    /// <paramref name="configured"/> when set, otherwise <paramref name="parts"/> under the repository root.
    /// </summary>
    public static string Resolve(string? configured, params ReadOnlySpan<string> parts) =>
        string.IsNullOrWhiteSpace(configured) ? Path.Combine([Root, .. parts]) : Path.GetFullPath(configured);

    private static string Find()
    {
        foreach (string start in (string[])[AppContext.BaseDirectory, Directory.GetCurrentDirectory()])
        {
            for (DirectoryInfo? folder = new(start); folder is not null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, Marker)))
                {
                    return folder.FullName;
                }
            }
        }

        return Directory.GetCurrentDirectory();
    }
}
