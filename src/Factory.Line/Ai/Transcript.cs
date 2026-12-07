using System.Runtime.CompilerServices;
using Factory.Line.Records;
using Microsoft.Extensions.AI;

namespace Factory.Line.Ai;

/// <summary>
/// One run's transcript: every instruction, message, tool call and tool result, in order, kept in <c>factory.db</c>.
/// </summary>
/// <remarks>
/// Traces show the shape and timing of a run; a transcript is what you read to understand <i>why</i> a station did
/// what it did. The two are kept apart on purpose: traces live in the dashboard's memory, transcripts survive it.
/// </remarks>
/// <param name="store">Where entries are written.</param>
/// <param name="runId">The run they belong to.</param>
/// <param name="enabled">When false, nothing is recorded.</param>
public sealed class Transcript(RunStore store, string runId, bool enabled)
{
    private int _sequence;

    /// <summary>
    /// Records one entry.
    /// </summary>
    /// <param name="station">Which station's conversation it belongs to.</param>
    /// <param name="role">system, user, assistant or tool.</param>
    /// <param name="kind">instructions, text, tool-call or tool-result.</param>
    /// <param name="name">The tool's name for tool calls and results.</param>
    /// <param name="content">The text, the call's arguments, or the tool's result.</param>
    public void Add(string station, string role, string kind, string? name, string content)
    {
        if (enabled)
        {
            store.RecordTranscript(runId, Interlocked.Increment(ref _sequence), station, role, kind, name, content);
        }
    }
}

/// <summary>
/// <see cref="IChatClient"/> middleware that writes a station's conversation into the run's <see cref="Transcript"/>.
/// </summary>
/// <remarks>
/// <para>
/// An agent resends the whole conversation on every model call, and the function-invocation loop adds the tool
/// results to it. So on each call this records only the messages it has not seen yet, then the model's answer.
/// </para>
/// <para>
/// It sits innermost in the chat client pipeline, so it records exactly what the model was sent and what it said,
/// including every turn of the tool-calling loop.
/// </para>
/// </remarks>
/// <param name="inner">The client being recorded.</param>
/// <param name="transcript">The run's transcript.</param>
/// <param name="station">The station this client serves.</param>
public sealed class TranscriptChatClient(IChatClient inner, Transcript transcript, string station)
    : DelegatingChatClient(inner)
{
    private readonly Dictionary<string, string> _toolNames = [];
    private int _seen;
    private bool _instructionsRecorded;

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        List<ChatMessage> conversation = RecordRequest(messages, options);
        ChatResponse response = await base.GetResponseAsync(conversation, options, cancellationToken);
        RecordResponse(conversation, response);
        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatMessage> conversation = RecordRequest(messages, options);
        List<ChatResponseUpdate> updates = [];
        IAsyncEnumerable<ChatResponseUpdate> stream =
            base.GetStreamingResponseAsync(conversation, options, cancellationToken);
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
            yield return update;
        }

        RecordResponse(conversation, updates.ToChatResponse());
    }

    private List<ChatMessage> RecordRequest(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        List<ChatMessage> conversation = [.. messages];

        if (!_instructionsRecorded && options?.Instructions is { Length: > 0 } instructions)
        {
            transcript.Add(station, "system", "instructions", null, instructions);
            _instructionsRecorded = true;
        }

        // A conversation shorter than what was seen is a new one (a fresh session): record it from the start.
        if (conversation.Count < _seen)
        {
            _seen = 0;
        }

        foreach (ChatMessage message in conversation.Skip(_seen))
        {
            Record(message);
        }

        return conversation;
    }

    private void RecordResponse(List<ChatMessage> conversation, ChatResponse response)
    {
        foreach (ChatMessage message in response.Messages)
        {
            Record(message);
        }

        _seen = conversation.Count + response.Messages.Count;
    }

    private void Record(ChatMessage message)
    {
        string role = message.Role.Value;
        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case TextContent { Text.Length: > 0 } text:
                    transcript.Add(station, role, "text", null, text.Text);
                    break;

                case FunctionCallContent call:
                    _toolNames[call.CallId] = call.Name;
                    string arguments = call.Arguments is null
                        ? ""
                        : string.Join("\n", call.Arguments.Select(argument => $"{argument.Key}: {argument.Value}"));
                    transcript.Add(station, role, "tool-call", call.Name, arguments);
                    break;

                case FunctionResultContent result:
                    string name = _toolNames.GetValueOrDefault(result.CallId, result.CallId);
                    transcript.Add(station, role, "tool-result", name, result.Result?.ToString() ?? "");
                    break;
            }
        }
    }
}
