using System.ComponentModel;
using Microsoft.Agents.AI.Workflows;

namespace Factory.Line.Workflow;

// The messages that travel along the workflow's edges.
//
// In Agent Framework workflows, executors talk by sending typed messages; an edge forwards a message to the next
// executor, and a typed edge (AddEdge<T>) forwards only messages of type T. So the message types ARE the protocol of
// the line: this file lists every hand-off that can happen, and FactoryWorkflow.cs says where each one goes. One
// record per kind of hand-off, even when two look alike, keeps routing unambiguous.

/// <summary>
/// The planner's output: what the developer should build. Produced as structured output by the planner agent.
/// </summary>
/// <remarks>
/// The <c>[Description]</c> attributes become the descriptions in the JSON schema the model is asked to follow.
/// </remarks>
public sealed record ImportPlan(
    [property: Description("The field separator, for example ';' or 'tab'.")]
    string Delimiter,
    [property: Description("The 1-based line number of the header row.")]
    int HeaderLine,
    [property: Description("The date format the samples use, for example 'dd.MM.yyyy'.")]
    string DateFormat,
    [property: Description("How amounts are written: the decimal and thousands separators.")]
    string NumberFormat,
    [property: Description("Which column or columns carry the amount, and how to tell money in from money out.")]
    string AmountRule,
    [property: Description("Rows that are not transactions, and how to recognise them.")]
    IReadOnlyList<string> RowsToSkip,
    [property: Description("What the work order and samples leave unclear. Each one is a question for the analyst.")]
    IReadOnlyList<string> OpenQuestions);

/// <summary>
/// The developer's output: a candidate profile.
/// </summary>
/// <remarks>
/// The profile is taken from the workbench (what the <c>write_profile</c> tool saved), not from what the model says
/// it wrote.
/// </remarks>
/// <param name="Profile">The profile, as JSON text.</param>
/// <param name="Round">Which developer round of the current build cycle produced it.</param>
/// <param name="Summary">The developer's own summary.</param>
public sealed record Candidate(string Profile, int Round, string Summary);

/// <summary>
/// The samples fail and rounds are left: back to the developer with the full report (the dev set is visible).
/// </summary>
public sealed record DevTestsFailed(Candidate Candidate, string Report);

/// <summary>
/// The samples pass: on to the gatekeeper.
/// </summary>
public sealed record DevTestsPassed(Candidate Candidate, int Samples);

/// <summary>
/// The gatekeeper refused the candidate: back to the developer with the rules it broke.
/// </summary>
public sealed record GateRejected(Candidate Candidate, IReadOnlyList<string> Violations);

/// <summary>
/// The gatekeeper let the candidate through: on to the verifier.
/// </summary>
public sealed record GatePassed(Candidate Candidate);

/// <summary>
/// The verifier rejected a submission and the budget has room: back to the developer with counts and tags.
/// </summary>
public sealed record HoldoutFeedback(Candidate Candidate, VerdictView Verdict);

/// <summary>
/// The verifier accepted a submission: on to release.
/// </summary>
public sealed record Accepted(Candidate Candidate, VerdictView Verdict);

/// <summary>
/// Any station can stop the line; the stop station turns this into the run's outcome.
/// </summary>
public sealed record LineStopped(string Station, string Reason);

/// <summary>
/// The workflow's output: how the run ended.
/// </summary>
/// <param name="Bank">The bank.</param>
/// <param name="Accepted">True when a profile was accepted and released.</param>
/// <param name="Reason">Why the run ended.</param>
/// <param name="ProfileHash">The released profile's hash, when accepted.</param>
public sealed record RunOutcome(string Bank, bool Accepted, string Reason, string? ProfileHash);

/// <summary>
/// A custom workflow event: "station X says Y".
/// </summary>
/// <remarks>
/// Executors raise it with <c>context.ReportAsync</c> (<see cref="StationReports"/>); the host sees it in the event
/// stream next to the framework's own events. Custom events are how executors report progress without knowing
/// anything about a screen or a database.
/// </remarks>
/// <param name="station">The station that raised the event.</param>
/// <param name="message">What happened, in a sentence.</param>
public sealed class StationEvent(string station, string message) : WorkflowEvent(message)
{
    /// <summary>
    /// The station that raised the event.
    /// </summary>
    public string Station { get; } = station;

    /// <summary>
    /// What happened, in a sentence.
    /// </summary>
    public string Message { get; } = message;
}

/// <summary>
/// A C# 14 extension block: one call for a station to say what it did.
/// </summary>
internal static class StationReports
{
    extension(IWorkflowContext context)
    {
        /// <summary>
        /// Raises a <see cref="StationEvent"/>: what <paramref name="station"/> did, in a sentence, for the control
        /// room, the logs and the run's records.
        /// </summary>
        public ValueTask ReportAsync(string station, string message, CancellationToken cancellationToken) =>
            context.AddEventAsync(new StationEvent(station, message), cancellationToken);
    }
}
