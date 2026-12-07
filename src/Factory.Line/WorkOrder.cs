using Factory.Profiles;

namespace Factory.Line;

/// <summary>
/// What the analyst hands the factory: a brief, and sample exports with the statements they must import as.
/// </summary>
/// <remarks>
/// The work order is one of the two places a person touches the line (the other is the factory engineer's prompts).
/// If a run goes wrong because the work order was unclear, the fix is a better work order, never a hand-edited
/// profile.
/// </remarks>
/// <param name="Bank">The bank id, which is also its folder name.</param>
/// <param name="Brief">The analyst's <c>work-order.md</c>.</param>
/// <param name="Samples">The sample exports: the dev set, which the line may see in full.</param>
public sealed record WorkOrder(string Bank, string Brief, IReadOnlyList<TestCase> Samples)
{
    /// <summary>
    /// The banks with a work order.
    /// </summary>
    public static IReadOnlyList<string> List(string folder) =>
        Directory.Exists(folder)
            ? [.. Directory.EnumerateDirectories(folder)
                .Where(dir => File.Exists(Path.Combine(dir, "work-order.md")))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// Loads the work order for <paramref name="bank"/>.
    /// </summary>
    public static WorkOrder Load(string folder, string bank)
    {
        string dir = Path.Combine(folder, bank);
        string brief = File.ReadAllText(Path.Combine(dir, "work-order.md"));
        return new WorkOrder(bank, brief, TestCase.LoadFolder(Path.Combine(dir, "samples")));
    }

    /// <summary>
    /// The first lines of a sample, with tabs made visible, for a prompt.
    /// </summary>
    public static string Preview(TestCase sample, int maxLines = 12)
    {
        IEnumerable<string> lines = sample.Csv
            .ReplaceLineEndings("\n")
            .Split('\n')
            .Take(maxLines)
            .Select(line => line.Replace("\t", "<TAB>", StringComparison.Ordinal));

        return $"### {sample.Name}.csv\n```\n{string.Join("\n", lines)}\n```";
    }
}

/// <summary>
/// The stations' names. Each is also its workflow executor's id, which is how the control room lights them up.
/// </summary>
public static class Stations
{
    /// <summary>
    /// An agent: work order to plan.
    /// </summary>
    public const string Planner = "planner";

    /// <summary>
    /// An agent with tools: plan to profile, and every rework.
    /// </summary>
    public const string Developer = "developer";

    /// <summary>
    /// Code: runs the samples.
    /// </summary>
    public const string DevTests = "dev-tests";

    /// <summary>
    /// Code: the factory's rules.
    /// </summary>
    public const string Gatekeeper = "gatekeeper";

    /// <summary>
    /// A remote agent, owned by another team, over A2A.
    /// </summary>
    public const string Verifier = "verifier";

    /// <summary>
    /// Code: publishes an accepted profile.
    /// </summary>
    public const string Release = "release";

    /// <summary>
    /// Code: ends a run that could not finish.
    /// </summary>
    public const string Stop = "stop";
}
