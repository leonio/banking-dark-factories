using System.Security.Cryptography;
using System.Text;
using Factory.Line.Ai;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Factory.Line.Agents;

/// <summary>
/// Builds the two agent stations from their prompt files.
/// </summary>
/// <remarks>
/// <para>
/// In Agent Framework an <see cref="AIAgent"/> is the unit you run, put in a workflow, host, or call over A2A.
/// <see cref="ChatClientAgent"/> is the implementation backed by any <see cref="IChatClient"/>: it owns the
/// instructions, the tools and the chat history (kept in an <see cref="AgentSession"/>), and runs the model ⇄ tool
/// loop. <c>chatClient.AsAIAgent(options)</c> creates one.
/// </para>
/// <para>
/// Everything that makes the stations different is data: a Markdown prompt and a tool list. A change to a prompt is
/// a change to the factory, so <see cref="StationVersion"/> fingerprints them, and every run records which version
/// of the line built it. "How many factory changes did it take" is then a query, not a memory.
/// </para>
/// </remarks>
/// <param name="options">The line's settings.</param>
/// <param name="chatClients">Creates each station's chat client.</param>
public sealed class StationAgents(FactoryOptions options, ChatClientFactory chatClients)
{
    /// <summary>
    /// A short fingerprint of the prompts. Two runs with the same version ran the same factory.
    /// </summary>
    public string StationVersion => Fingerprint();

    /// <summary>
    /// The planner: instructions only; it answers with an <c>ImportPlan</c> as structured output.
    /// </summary>
    public AIAgent CreatePlanner(TokenMeter meter, Transcript transcript) => Traced(
        chatClients.Create(Stations.Planner, meter, transcript).AsAIAgent(new ChatClientAgentOptions
        {
            Name = Stations.Planner,
            Description = "Turns a work order and sample exports into an import plan.",
            ChatOptions = new ChatOptions { Instructions = Prompt(Stations.Planner) },
        }));

    /// <summary>
    /// The developer: instructions and the workbench's tools.
    /// </summary>
    public AIAgent CreateDeveloper(TokenMeter meter, Transcript transcript, Workbench workbench) => Traced(
        chatClients.Create(Stations.Developer, meter, transcript).AsAIAgent(new ChatClientAgentOptions
        {
            Name = Stations.Developer,
            Description = "Writes and fixes an import profile with its tools until the samples pass.",
            ChatOptions = new ChatOptions { Instructions = Prompt(Stations.Developer), Tools = workbench.Tools },
        }));

    /// <summary>
    /// Wraps an agent in OpenTelemetry: a span per agent run, around the chat client's spans for each model call.
    /// </summary>
    /// <remarks>
    /// Agents compose like chat clients do: <c>agent.AsBuilder()</c> stacks decorators around an <see cref="AIAgent"/>,
    /// and the result is still an <see cref="AIAgent"/>, so the workflow neither knows nor cares.
    /// </remarks>
    private AIAgent Traced(AIAgent agent) => agent.AsBuilder()
        .UseOpenTelemetry(
            LineTelemetry.AgentSourceName,
            traced => traced.EnableSensitiveData = options.Telemetry.CaptureContent)
        .Build();

    private string Prompt(string station) => File.ReadAllText(Path.Combine(options.Prompts, $"{station}.md"));

    // Read every time, so a prompt the factory engineer edits counts from the next run, without a restart.
    private string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory.EnumerateFiles(options.Prompts, "*.md").Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(file) + "\n"));
            hash.AppendData(Encoding.UTF8.GetBytes(File.ReadAllText(file).ReplaceLineEndings("\n")));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }
}
