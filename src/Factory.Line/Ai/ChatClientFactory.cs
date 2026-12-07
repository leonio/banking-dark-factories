using System.ClientModel;
using Factory.Line.Ai.Scripted;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;

namespace Factory.Line.Ai;

/// <summary>
/// Creates the <see cref="IChatClient"/> each agent station runs on.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IChatClient"/> (Microsoft.Extensions.AI) is the provider-neutral abstraction Agent Framework's
/// <c>ChatClientAgent</c> is built on. Every agent here is "a chat client, instructions, tools", so switching from
/// the scripted stand-in to OpenAI, Azure OpenAI or a local model is this one file. Nothing downstream changes.
/// </para>
/// <para>
/// One client per station, so the scripted model can script each station separately, and a real deployment could
/// give the planner a cheaper model than the developer.
/// </para>
/// </remarks>
/// <param name="options">The line's settings.</param>
/// <param name="loggerFactory">Where the chat clients log.</param>
public sealed class ChatClientFactory(FactoryOptions options, ILoggerFactory loggerFactory)
{
    /// <summary>
    /// Creates the client for <paramref name="station"/>: traced, logged, metered against the run's budget, and
    /// recorded in the run's transcript.
    /// </summary>
    public IChatClient Create(string station, TokenMeter meter, Transcript transcript)
    {
        IChatClient inner = options.Provider switch
        {
            ModelProvider.Scripted => new ScriptedChatClient(station, ScriptedModel.For(station), TimeSpan.FromMilliseconds(options.ScriptedDelayMs)),
            _ => CreateOpenAICompatible(),
        };

        // AsBuilder() stacks middleware around the client; the first one added is the outermost. From the outside in:
        //   UseOpenTelemetry      a span per model call, with model, token counts, finish reason and (when content
        //                         capture is on) the messages, following the OpenTelemetry GenAI semantic conventions;
        //                         plus token-usage and duration metrics
        //   UseLogging            structured logs of each call (message content only at Trace level)
        //   MeteredChatClient     the token budget
        //   TranscriptChatClient  every message, tool call and result, into factory.db
        return inner.AsBuilder()
            .UseOpenTelemetry(loggerFactory, LineTelemetry.ChatSourceName, client => client.EnableSensitiveData = options.Telemetry.CaptureContent)
            .UseLogging(loggerFactory)
            .Use(client => new MeteredChatClient(client, meter))
            .Use(client => new TranscriptChatClient(client, transcript, station))
            .Build();
    }

    /// <summary>
    /// OpenAI, Azure OpenAI's v1 API, Ollama and most gateways speak the OpenAI wire protocol, so one SDK and an
    /// endpoint covers them all.
    /// </summary>
    private IChatClient CreateOpenAICompatible()
    {
        if (options.ApiKey is not { Length: > 0 } apiKey)
        {
            throw new InvalidOperationException(
                "Factory:ApiKey is required for the OpenAI provider. Set FACTORY_API_KEY in .env for Docker Compose.");
        }

        var client = new OpenAIClient(new ApiKeyCredential(apiKey), new OpenAIClientOptions
        {
            Endpoint = string.IsNullOrWhiteSpace(options.Endpoint) ? null : new Uri(options.Endpoint),
        });

        // The Chat Completions API. The Responses API (client.GetResponsesClient().AsIChatClient(model)) works the
        // same way from here on.
        return client.GetChatClient(options.Model).AsIChatClient();
    }
}
