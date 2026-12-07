using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Factory.Line.Ai.Scripted;

/// <summary>
/// Everything a script needs to decide what the "model" says next.
/// </summary>
/// <param name="Station">The station the client belongs to.</param>
/// <param name="Messages">The whole conversation so far, as the agent sends it.</param>
public sealed record ScriptedTurn(string Station, List<ChatMessage> Messages)
{
    /// <summary>
    /// The first user message: the station's task.
    /// </summary>
    public string FirstUserText => Messages.Find(m => m.Role == ChatRole.User)?.Text ?? "";

    /// <summary>
    /// Messages after the most recent user message: the tool calls and results of the current turn.
    /// </summary>
    public IEnumerable<ChatMessage> SinceLastUserMessage =>
        Messages.Skip(Messages.FindLastIndex(message => message.Role == ChatRole.User) + 1);

    /// <summary>
    /// Every tool call in the conversation, oldest first.
    /// </summary>
    public IEnumerable<FunctionCallContent> AllCalls =>
        Messages.SelectMany(message => message.Contents.OfType<FunctionCallContent>());
}

/// <summary>
/// An <see cref="IChatClient"/> that answers from a C# script instead of a model.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why fake the model at the <see cref="IChatClient"/> seam?</b> It is the narrowest point that still exercises
/// the whole stack for real: the agent, structured output, the automatic function-invocation
/// loop (the script really returns <see cref="FunctionCallContent"/> and the real tools really run), the workflow,
/// the A2A call to the verifier and the records. Only token generation is fake.
/// </para>
/// <para>
/// It reports an estimated token usage (characters / 4) so the budget and cost measures have something to count.
/// </para>
/// </remarks>
/// <param name="station">The station the client serves.</param>
/// <param name="script">What the "model" says for a given turn.</param>
/// <param name="delay">How long each answer takes, so people can watch the line work.</param>
public sealed class ScriptedChatClient(string station, Func<ScriptedTurn, ChatResponse> script, TimeSpan delay)
    : IChatClient
{
    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken);
        List<ChatMessage> conversation = [.. messages];
        ChatResponse response = script(new ScriptedTurn(station, conversation));

        response.ModelId ??= $"scripted-{station}";
        response.Usage ??= new UsageDetails
        {
            InputTokenCount = conversation.Sum(Characters) / 4,
            OutputTokenCount = response.Messages.Sum(Characters) / 4,
        };
        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) => (serviceType, serviceKey) switch
    {
        (_, not null) => null,
        _ when serviceType == typeof(ChatClientMetadata) =>
            new ChatClientMetadata("scripted", providerUri: null, defaultModelId: $"scripted-{station}"),
        _ when serviceType.IsInstanceOfType(this) => this,
        _ => null,
    };

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private static int Characters(ChatMessage message) => message.Contents.Sum(content => content switch
    {
        TextContent text => text.Text.Length,
        FunctionCallContent call => call.Arguments?.Sum(argument => argument.Value?.ToString()?.Length ?? 0) ?? 0,
        FunctionResultContent result => result.Result?.ToString()?.Length ?? 0,
        _ => 0,
    });
}
