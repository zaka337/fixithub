using System.ClientModel;
using System.Text;
using FixItHub.Application.Assistant;
using OpenAI;
using OpenAI.Chat;

namespace FixItHub.Infrastructure.Assistant;

/// <summary>Provider settings. They live on the SERVER (environment variables or secrets); the MAUI app never sees the key.</summary>
public sealed class AiProviderOptions
{
    public const string SectionName = "AI";

    /// <summary>"OpenAI" (any OpenAI-compatible endpoint) or "Offline" (a deterministic development provider that needs no key).</summary>
    public string Provider { get; set; } = "Offline";

    public string? ApiKey { get; set; }

    public string Model { get; set; } = "gpt-4o-mini";

    /// <summary>Optional: another OpenAI-compatible endpoint (Azure OpenAI, a local Ollama server ...).</summary>
    public string? Endpoint { get; set; }
}

/// <summary>Calls an OpenAI-compatible chat completions API with the official OpenAI client. Output length and time are bounded.</summary>
public sealed class OpenAiChatCompletionProvider(AiProviderOptions settings) : IChatCompletionProvider
{
    public async Task<string> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            throw new AssistantProviderException("The AI provider is not configured (AI:ApiKey is empty).");
        }

        try
        {
            var options = new OpenAIClientOptions();
            if (!string.IsNullOrWhiteSpace(settings.Endpoint))
            {
                options.Endpoint = new Uri(settings.Endpoint);
            }

            var client = new ChatClient(settings.Model, new ApiKeyCredential(settings.ApiKey), options);
            var messages = new List<ChatMessage> { new SystemChatMessage(request.SystemPrompt) };
            foreach (var turn in request.History)
            {
                messages.Add(turn.Role == "assistant" ? new AssistantChatMessage(turn.Text) : new UserChatMessage(turn.Text));
            }

            messages.Add(new UserChatMessage(request.UserPrompt));

            var completion = await client.CompleteChatAsync(
                messages, new ChatCompletionOptions { MaxOutputTokenCount = request.MaxOutputTokens, Temperature = 0.2f }, cancellationToken);
            return string.Concat(completion.Value.Content.Select(part => part.Text));
        }
        catch (Exception ex) when (ex is ClientResultException or HttpRequestException or InvalidOperationException or UriFormatException)
        {
            throw new AssistantProviderException("The AI provider request failed.", ex);
        }
    }
}

/// <summary>
/// A development provider that needs no key and no network: it answers from the evidence by quoting it with citations. It makes the
/// whole flow (retrieval, citations, history) runnable offline. It is NOT the demonstration provider: use AI:Provider=OpenAI for that.
/// </summary>
public sealed class OfflineChatCompletionProvider : IChatCompletionProvider
{
    public Task<string> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder("Here is what the records show:\n\n");
        // Three records plus, when one exists, the best maintenance guidance (it comes last in the context).
        var quoted = request.Context.Where(c => c.Source.Kind != "knowledge").Take(3).Concat(request.Context.Where(c => c.Source.Kind == "knowledge").Take(1));
        foreach (var item in quoted)
        {
            var line = item.Text.Length > 260 ? item.Text[..260] + "..." : item.Text;
            text.Append("- ").Append(line).Append(" [").Append(item.Label).AppendLine("]");
        }

        return Task.FromResult(text.ToString());
    }
}
