using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Factory.Profiles;
using Microsoft.Extensions.AI;

namespace Factory.Line.Agents;

/// <summary>
/// The developer agent's bench: the tools it works with, and the one piece of state that matters, the current
/// profile.
/// </summary>
/// <remarks>
/// <para>
/// <b>Tools in Agent Framework are plain .NET methods.</b> <c>AIFunctionFactory.Create</c> turns a method into an
/// <see cref="AIFunction"/>: its <see cref="DescriptionAttribute"/>s become the description and JSON schema the model
/// sees, and the agent's function-invocation loop calls the method when the model asks for it.
/// </para>
/// <para>
/// <b>The product goes in through a tool, not through the answer.</b> A tool lets the model write, test and fix in
/// one turn, keeps its final answer a short summary, and gives the line an exact copy of what was tested. The
/// workflow takes the candidate from here, from what the tools did, never from what the model says it did.
/// </para>
/// </remarks>
/// <param name="workOrder">The work order whose samples the tools show and test against.</param>
public sealed class Workbench(WorkOrder workOrder)
{
    /// <summary>
    /// The latest profile the developer wrote; empty until the first <c>write_profile</c>.
    /// </summary>
    public string Profile { get; private set; } = "";

    /// <summary>
    /// The tools, ready for <c>ChatOptions.Tools</c>.
    /// </summary>
    public IList<AITool> Tools =>
    [
        AIFunctionFactory.Create(ListSamples, "list_samples"),
        AIFunctionFactory.Create(ReadSample, "read_sample"),
        AIFunctionFactory.Create(WriteProfile, "write_profile"),
        AIFunctionFactory.Create(RunDevTests, "run_dev_tests"),
    ];

    [Description("Lists the analyst's sample exports for this bank, with what each one shows.")]
    private string ListSamples() => string.Join("\n", workOrder.Samples.Select(sample =>
        $"- {sample.Name} tags: {string.Join(", ", sample.Tags)}. {sample.Expected.Note}"));

    [Description("Shows one sample export in full (tabs shown as <TAB>) and the exact statement it must import as.")]
    private string ReadSample([Description("The sample name from list_samples")] string name)
    {
        string wanted = name.EndsWith(".csv", StringComparison.Ordinal) ? name[..^4] : name;
        if (workOrder.Samples.FirstOrDefault(sample => sample.Name == wanted) is not { } sample)
        {
            return $"No sample called '{name}'. Call list_samples.";
        }

        string expected = JsonSerializer.Serialize(
            sample.Expected.Transactions, ProfileJson.Default.IReadOnlyListTransaction);

        return $"{WorkOrder.Preview(sample, maxLines: 200)}\n\nExpected transactions:\n{expected}";
    }

    [Description("Saves the complete import profile (one JSON document), replacing the previous version.")]
    private string WriteProfile([Description("The complete profile as JSON")] string profile)
    {
        Profile = profile;
        return $"Saved {profile.Length:N0} characters. Call run_dev_tests to check it.";
    }

    [Description("Checks the saved profile and runs it on every sample. Says exactly what failed.")]
    private string RunDevTests() => DevTestReport.Run(Profile, workOrder.Samples).Text;
}

/// <summary>
/// The result of running a profile on the samples, as a report a developer (model or person) can act on.
/// </summary>
/// <param name="Passed">True when the profile is valid and every sample passes.</param>
/// <param name="Summary">One line, for the event feed.</param>
/// <param name="Text">The full report. Everything about the dev set may be shown.</param>
public sealed record DevTestReport(bool Passed, string Summary, string Text)
{
    /// <summary>
    /// Checks <paramref name="profileJson"/> and runs it on <paramref name="samples"/>.
    /// </summary>
    public static DevTestReport Run(string profileJson, IReadOnlyList<TestCase> samples)
    {
        if (string.IsNullOrWhiteSpace(profileJson))
        {
            return new DevTestReport(
                Passed: false,
                Summary: "no profile written yet",
                Text: "No profile has been written yet. Call write_profile first.");
        }

        if (!ImportProfile.TryParse(profileJson, out ImportProfile? profile, out IReadOnlyList<string> problems))
        {
            return new DevTestReport(
                Passed: false,
                Summary: $"invalid profile: {problems[0]}",
                Text: "The profile cannot be used:\n" + string.Join("\n", problems.Select(problem => "- " + problem)));
        }

        IReadOnlyList<CaseResult> results = Bench.Run(profile, samples);
        string summary = $"{results.PassedCount} of {results.Count} samples pass";
        var text = new StringBuilder(summary + ".");
        foreach (CaseResult failed in results.Where(result => !result.Passed))
        {
            text.Append($"\n\nFAILED {failed.Case.Name} [{string.Join(", ", failed.Case.Tags)}]: {failed.Outcome}");
            foreach (string detail in failed.Details)
            {
                text.Append($"\n  {detail}");
            }
        }

        return new DevTestReport(results.AllPassed, summary, text.ToString());
    }
}
