using Factory.Profiles;

namespace Factory.Verifier;

/// <summary>
/// The verifier's settings, bound from the <c>Verifier</c> configuration section, or <c>Verifier__*</c> environment
/// variables in Docker.
/// </summary>
/// <remarks>
/// Paths default to folders in the repository, so <c>dotnet run</c> needs no setup.
/// </remarks>
public sealed class VerifierOptions
{
    /// <summary>
    /// The instruments folder: one folder per bank with its reference profile, holdout set and field set. The line
    /// never sees it.
    /// </summary>
    public string? InstrumentsDir { get; set; }

    /// <summary>
    /// Where the verifier keeps its own SQLite database, <c>verifier.db</c>.
    /// </summary>
    public string? DataDir { get; set; }

    /// <summary>
    /// Where the line's release station publishes accepted profiles. Read only, and only by the field run.
    /// </summary>
    public string? ReleasesDir { get; set; }

    /// <summary>
    /// The bearer token callers must present. A real fleet would use short-lived tokens from an identity provider.
    /// </summary>
    public string Token { get; set; } = "dev-token";

    /// <summary>
    /// The base URL other services use to reach this one; it goes into the agent card.
    /// </summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5180";

    /// <summary>
    /// Submissions allowed per run and bank. Each rejection tells the line a little about the holdout.
    /// </summary>
    public int SubmissionBudget { get; set; } = 5;

    /// <summary>
    /// The mutation score the holdout must reach before the verifier accepts any submission.
    /// </summary>
    public double CalibrationThreshold { get; set; } = 0.9;

    /// <summary>
    /// The configured instruments folder, or <c>instruments/</c> in the repository.
    /// </summary>
    public string Instruments => RepoPaths.Resolve(InstrumentsDir, "instruments");

    /// <summary>
    /// The configured data folder, or <c>data/verifier/</c> in the repository.
    /// </summary>
    public string Data => RepoPaths.Resolve(DataDir, "data", "verifier");

    /// <summary>
    /// The configured releases folder, or <c>data/factory/releases/</c> in the repository.
    /// </summary>
    public string Releases => RepoPaths.Resolve(ReleasesDir, "data", "factory", "releases");
}
