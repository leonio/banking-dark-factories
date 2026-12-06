using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Factory.Verifier;

/// <summary>
/// The verifier, in the shape of an Agent Framework <see cref="AIAgent"/>, so it can be hosted over A2A like any
/// other agent. There is no model inside: a verifier must be deterministic code, or it is not a gauge.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why make a non-AI service an <see cref="AIAgent"/>?</b> Because the platform should not care. The line calls
/// it exactly as it would call a model-backed reviewer owned by another team: discover the card, pin the contract,
/// send a message, read the answer. Whether the team behind the card uses a model, rules or a test bench is its own
/// business.
/// </para>
/// <para>
/// An <see cref="AIAgent"/> subclass implements a run (plus a streaming run), and creating, serialising and
/// deserialising a session. A stateless agent like this one needs no session state, so the session is empty.
/// </para>
/// </remarks>
/// <param name="verifier">The plain .NET class that does the work.</param>
public sealed class VerifierAgent(HoldoutVerifier verifier) : AIAgent
{
    private static readonly JsonElement EmptyState = JsonElement.Parse("{}");

    /// <inheritdoc />
    public override string? Name => VerifierContract.AgentName;

    /// <inheritdoc />
    public override string? Description =>
        "Runs a candidate import profile against the hidden holdout set and answers with counts and tags.";

    /// <summary>
    /// The input is one JSON <see cref="Submission"/> in the last user message; the answer is one JSON
    /// <see cref="Verdict"/>.
    /// </summary>
    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        string text = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";

        Verdict verdict;
        try
        {
            Submission submission = JsonSerializer.Deserialize(text, VerifierJson.Default.Submission)
                ?? throw new JsonException("empty submission");
            verdict = await verifier.VerifyAsync(submission, cancellationToken);
        }
        catch (JsonException)
        {
            verdict = new Verdict("invalid-request", false, 0, 0, 0, 0, [],
                "Send one JSON submission as described by /.well-known/agent-contract.json.", []);
        }

        string answer = JsonSerializer.Serialize(verdict, VerifierJson.Default.Verdict);
        return new AgentResponse(new ChatMessage(ChatRole.Assistant, answer));
    }

    /// <summary>
    /// Streaming is not meaningful for a single verdict; the one update is the whole answer.
    /// </summary>
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        AgentResponse response = await RunCoreAsync(messages, session, options, cancellationToken);
        foreach (AgentResponseUpdate update in response.ToAgentResponseUpdates())
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) =>
        new(new StatelessSession());

    /// <inheritdoc />
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) =>
        new(EmptyState);

    /// <inheritdoc />
    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement serializedState,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) =>
        new(new StatelessSession());

    /// <summary>
    /// Each verification stands alone, so there is nothing to remember between calls.
    /// </summary>
    private sealed class StatelessSession : AgentSession;
}
