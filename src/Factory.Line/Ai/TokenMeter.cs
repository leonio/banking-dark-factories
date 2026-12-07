using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Factory.Line.Ai;

/// <summary>
/// Counts the tokens a work order spends and stops the run when it hits its budget.
/// </summary>
/// <remarks>
/// Unattended loops spend money. A run that stops rather than spends is part of the design, not an afterthought.
/// </remarks>
/// <param name="budget">Total tokens (input plus output) the work order may use.</param>
public sealed class TokenMeter(long budget)
{
    private long _input;
    private long _output;
    private int _calls;

    /// <summary>
    /// Input tokens so far.
    /// </summary>
    public long InputTokens => Interlocked.Read(ref _input);

    /// <summary>
    /// Output tokens so far.
    /// </summary>
    public long OutputTokens => Interlocked.Read(ref _output);

    /// <summary>
    /// Model calls so far: one per round trip, including each tool-calling turn.
    /// </summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>
    /// Throws when the budget is spent, before the next call goes out.
    /// </summary>
    public void EnsureWithinBudget()
    {
        if (InputTokens + OutputTokens >= budget)
        {
            throw new TokenBudgetExceededException($"The work order's budget of {budget:N0} tokens is spent.");
        }
    }

    /// <summary>
    /// Adds one response's usage.
    /// </summary>
    public void Add(UsageDetails? usage)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Add(ref _input, usage?.InputTokenCount ?? 0);
        Interlocked.Add(ref _output, usage?.OutputTokenCount ?? 0);
    }

    /// <summary>
    /// The cost so far at the given prices per million tokens.
    /// </summary>
    public decimal Cost(decimal inputPerMillion, decimal outputPerMillion) =>
        (InputTokens * inputPerMillion + OutputTokens * outputPerMillion) / 1_000_000m;
}

/// <summary>
/// Thrown when a work order has spent its token budget.
/// </summary>
/// <param name="message">What was spent.</param>
public sealed class TokenBudgetExceededException(string message) : Exception(message);

/// <summary>
/// <see cref="IChatClient"/> middleware that feeds a <see cref="TokenMeter"/>.
/// </summary>
/// <remarks>
/// Microsoft.Extensions.AI composes chat clients the way ASP.NET Core composes middleware: each
/// <see cref="DelegatingChatClient"/> wraps the next and can act before and after the call. Agent Framework's
/// <c>ChatClientAgent</c> adds its own function-invocation middleware <i>outside</i> the client it is given, so this
/// meter sits inside the tool-calling loop and sees every model round trip, not just one per agent run.
/// </remarks>
/// <param name="inner">The client being metered.</param>
/// <param name="meter">The run's meter.</param>
public sealed class MeteredChatClient(IChatClient inner, TokenMeter meter) : DelegatingChatClient(inner)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        meter.EnsureWithinBudget();
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);
        meter.Add(response.Usage);
        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        meter.EnsureWithinBudget();
        UsageDetails? usage = null;
        IAsyncEnumerable<ChatResponseUpdate> updates =
            base.GetStreamingResponseAsync(messages, options, cancellationToken);
        await foreach (ChatResponseUpdate update in updates)
        {
            // Streaming responses report usage as a UsageContent item, usually in the last update.
            foreach (AIContent content in update.Contents)
            {
                if (content is UsageContent reported)
                {
                    usage = reported.Details;
                }
            }

            yield return update;
        }

        meter.Add(usage);
    }
}
