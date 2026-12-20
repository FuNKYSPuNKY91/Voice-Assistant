using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoiceAssistant.Models;

namespace VoiceAssistant.Services;

public sealed record OllamaChatResult(string Content, double? TokensPerSecond);

public sealed class OllamaChatClient : IDisposable
{
    public const string ProviderName = "Ollama";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public OllamaChatClient(HttpClient? httpClient = null, string model = "qwen3:8b")
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("http://localhost:11434/"),
            Timeout = TimeSpan.FromMinutes(10)
        };
        Model = model;
    }

    public string Model { get; }

    public async Task<IReadOnlyList<string>> GetInstalledModelsAsync(CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.GetAsync("api/tags", cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new InvalidOperationException(
                "Couldn't connect to Ollama at http://localhost:11434. Start Ollama and make sure it is running locally.",
                exception);
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Ollama returned HTTP {(int)response.StatusCode} while listing installed models. " +
                    "Start Ollama and choose Refresh to try again.");
            }

            var result = JsonSerializer.Deserialize<OllamaModelsResponse>(responseBody, JsonOptions);
            return result?.Models?
                       .Select(model => model.Name?.Trim())
                       .Where(name => !string.IsNullOrWhiteSpace(name))
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .Cast<string>()
                       .ToArray()
                   ?? [];
        }
    }

    public async Task LoadModelAsync(
        string model,
        CancellationToken cancellationToken = default,
        int? gpuOffloadLayers = null)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("Choose an installed Ollama model first.", nameof(model));
        }

        var request = new
        {
            model = model.Trim(),
            messages = Array.Empty<RequestMessage>(),
            stream = false,
            keep_alive = "5m",
            options = gpuOffloadLayers is { } layers ? new { num_gpu = layers } : null
        };

        HttpResponseMessage response;
        try
        {
            using var requestMessage = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = JsonContent.Create(request, options: JsonOptions)
            };
            response = await _httpClient.SendAsync(
                requestMessage,
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new InvalidOperationException(
                "Couldn't connect to Ollama at http://localhost:11434. Start Ollama and make sure it is running locally.",
                exception);
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<OllamaResponse>(responseBody, JsonOptions);
            if (!response.IsSuccessStatusCode)
            {
                var detail = string.IsNullOrWhiteSpace(result?.Error) ? response.ReasonPhrase : result.Error;
                throw new InvalidOperationException(
                    $"Ollama returned HTTP {(int)response.StatusCode} while loading '{model}': {detail ?? "unknown error"}. " +
                    $"Check that the model is installed (ollama pull {model}).");
            }

            if (!string.IsNullOrWhiteSpace(result?.Error))
            {
                throw new InvalidOperationException($"Ollama reported an error while loading '{model}': {result.Error}");
            }

            if (result is null)
            {
                throw new InvalidOperationException($"Ollama returned an empty response while loading '{model}'. Try again.");
            }
        }
    }

    public async Task<string> GetReplyAsync(IReadOnlyList<ChatMessage> conversation,
        string userMessage,
        string model,
        CancellationToken cancellationToken = default,
        int? gpuOffloadLayers = null,
        IReadOnlyList<ChatImage>? images = null)
    {
        var messages = conversation
            .Append(new ChatMessage("user", userMessage) { Images = images ?? [] })
            .Select(ToRequestMessage)
            .ToList();
        var result = await SendChatRequestAsync(
            model, messages, [], cancellationToken, gpuOffloadLayers: gpuOffloadLayers);
        return GetFinalContent(result);
    }

    public async Task<OllamaChatResult> GetAgentReplyAsync(
        IReadOnlyList<ChatMessage> conversation,
        string userMessage,
        string model,
        string systemPrompt,
        IReadOnlyList<OllamaToolDefinition> tools,
        Func<OllamaToolCall, CancellationToken, Task<string>> executeToolAsync,
        CancellationToken cancellationToken = default,
        Action<string>? onContentReceived = null,
        int? gpuOffloadLayers = null,
        IReadOnlyList<ChatImage>? images = null)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("Choose an installed Ollama model first.", nameof(model));
        }

        var messages = new List<RequestMessage> { new("system", systemPrompt) };
        messages.AddRange(conversation.Select(ToRequestMessage));
        messages.Add(ToRequestMessage(new ChatMessage("user", userMessage) { Images = images ?? [] }));

        const int maximumToolRounds = 4;
        const int maximumToolCalls = 8;
        var toolCallCount = 0;
        for (var round = 0; round <= maximumToolRounds; round++)
        {
            var result = await SendChatRequestAsync(
                model, messages, tools, cancellationToken, streamResponse: true,
                onContentReceived: onContentReceived, gpuOffloadLayers: gpuOffloadLayers);
            var message = result.Message;
            var toolCalls = message?.ToolCalls?.Select(call => call.ToToolCall()).ToArray() ?? [];
            if (toolCalls.Length == 0)
            {
                return new OllamaChatResult(GetFinalContent(result), GetTokensPerSecond(result));
            }

            onContentReceived?.Invoke(string.Empty);

            if (round == maximumToolRounds)
            {
                throw new InvalidOperationException("The agent reached the tool-call limit. Review the requested task and try again.");
            }

            if (tools.Count == 0)
            {
                throw new InvalidOperationException("This agent does not have tools enabled, so its tool request was not run.");
            }

            messages.Add(new RequestMessage(
                "assistant",
                message?.Content ?? string.Empty,
                toolCalls.Select(call => new RequestToolCall("function", new RequestFunctionCall(call.Name, call.Arguments))).ToArray()));

            foreach (var toolCall in toolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                toolCallCount++;
                if (toolCallCount > maximumToolCalls)
                {
                    throw new InvalidOperationException("The agent reached the tool-call limit. Review the requested task and try again.");
                }

                var toolResult = await executeToolAsync(toolCall, cancellationToken);
                messages.Add(new RequestMessage("tool", toolResult, ToolName: toolCall.Name));
            }
        }

        throw new InvalidOperationException("Ollama did not complete the agent response. Try again.");
    }

    private async Task<OllamaResponse> SendChatRequestAsync(
        string model,
        IReadOnlyList<RequestMessage> messages,
        IReadOnlyList<OllamaToolDefinition> tools,
        CancellationToken cancellationToken,
        bool streamResponse = false,
        Action<string>? onContentReceived = null,
        int? gpuOffloadLayers = null)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("Choose an installed Ollama model first.", nameof(model));
        }

        var request = new
        {
            model = model.Trim(),
            messages,
            tools = tools.Count == 0
                ? null
                : tools.Select(tool => new
                {
                    type = "function",
                    function = new
                    {
                        name = tool.Name,
                        description = tool.Description,
                        parameters = tool.Parameters
                    }
                }).ToArray(),
            stream = streamResponse,
            think = false,
            options = gpuOffloadLayers is { } layers ? new { num_gpu = layers } : null
        };

        HttpResponseMessage response;
        try
        {
            using var requestMessage = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = JsonContent.Create(request, options: JsonOptions)
            };
            response = await _httpClient.SendAsync(
                requestMessage,
                streamResponse ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new InvalidOperationException(
                "Couldn't connect to Ollama at http://localhost:11434. Start Ollama and make sure it is running locally.",
                exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var errorResult = JsonSerializer.Deserialize<OllamaResponse>(errorBody, JsonOptions);
                var detail = string.IsNullOrWhiteSpace(errorResult?.Error) ? response.ReasonPhrase : errorResult.Error;
                throw new InvalidOperationException(
                    $"Ollama returned HTTP {(int)response.StatusCode}: {detail ?? "unknown error"}. " +
                    $"Check that the '{model}' model is installed (ollama pull {model}).");
            }

            if (streamResponse)
            {
                return await ReadStreamingResponseAsync(response.Content, model, onContentReceived, cancellationToken);
            }

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<OllamaResponse>(responseBody, JsonOptions);
            if (!string.IsNullOrWhiteSpace(result?.Error))
            {
                throw new InvalidOperationException(
                    $"Ollama reported: {result.Error}. Check that the '{model}' model is installed (ollama pull {model}).");
            }

            return result ?? throw new InvalidOperationException("Ollama returned an empty response. Try again.");
        }
    }

    private static async Task<OllamaResponse> ReadStreamingResponseAsync(
        HttpContent responseContent,
        string model,
        Action<string>? onContentReceived,
        CancellationToken cancellationToken)
    {
        await using var responseStream = await responseContent.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(responseStream);
        var content = new StringBuilder();
        OllamaResponse? lastResponse = null;
        OllamaToolCallResponse[]? toolCalls = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var chunk = JsonSerializer.Deserialize<OllamaResponse>(line, JsonOptions)
                        ?? throw new InvalidOperationException("Ollama returned an empty response. Try again.");
            if (!string.IsNullOrWhiteSpace(chunk.Error))
            {
                throw new InvalidOperationException(
                    $"Ollama reported: {chunk.Error}. Check that the '{model}' model is installed (ollama pull {model}).");
            }

            lastResponse = chunk;
            if (!string.IsNullOrEmpty(chunk.Message?.Content))
            {
                content.Append(chunk.Message.Content);
                onContentReceived?.Invoke(content.ToString());
            }

            if (chunk.Message?.ToolCalls is { Length: > 0 } streamedToolCalls)
            {
                toolCalls = streamedToolCalls;
            }
        }

        if (lastResponse is null)
        {
            throw new InvalidOperationException("Ollama returned an empty response. Try again.");
        }

        lastResponse.Message = new OllamaMessage { Content = content.ToString(), ToolCalls = toolCalls };
        return lastResponse;
    }

    private static string GetFinalContent(OllamaResponse result)
    {
        var content = result.Message?.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("Ollama returned an empty reply. Try sending your message again.");
        }

        return content;
    }

    private static RequestMessage ToRequestMessage(ChatMessage message) => new(
        message.Role,
        message.Content,
        Images: message.Images.Count > 0 ? message.Images.Select(image => image.Base64).ToArray() : null);

    private static double? GetTokensPerSecond(OllamaResponse result)
    {
        if (result.EvalCount is not > 0 || result.EvalDuration is not > 0)
        {
            return null;
        }

        return result.EvalCount.Value * 1_000_000_000d / result.EvalDuration.Value;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed class OllamaResponse
    {
        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("message")]
        public OllamaMessage? Message { get; set; }

        [JsonPropertyName("eval_count")]
        public long? EvalCount { get; set; }

        [JsonPropertyName("eval_duration")]
        public long? EvalDuration { get; set; }
    }

    private sealed class OllamaModelsResponse
    {
        [JsonPropertyName("models")]
        public OllamaModel[]? Models { get; set; }
    }

    private sealed class OllamaModel
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class OllamaMessage
    {
        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("tool_calls")]
        public OllamaToolCallResponse[]? ToolCalls { get; set; }
    }

    private sealed class OllamaToolCallResponse
    {
        [JsonPropertyName("function")]
        public OllamaFunctionCall? Function { get; set; }

        public OllamaToolCall ToToolCall()
        {
            var name = Function?.Name;
            var arguments = Function?.Arguments;
            if (string.IsNullOrWhiteSpace(name) || arguments is null || arguments.Value.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Ollama returned a malformed tool call; it was not run.");
            }

            return new OllamaToolCall(name, arguments.Value.Clone());
        }
    }

    private sealed class OllamaFunctionCall
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("arguments")]
        public JsonElement? Arguments { get; set; }
    }

    private sealed record RequestMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("tool_calls")] IReadOnlyList<RequestToolCall>? ToolCalls = null,
        [property: JsonPropertyName("tool_name")] string? ToolName = null,
        [property: JsonPropertyName("images")] IReadOnlyList<string>? Images = null);

    private sealed record RequestToolCall(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] RequestFunctionCall Function);

    private sealed record RequestFunctionCall(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("arguments")] JsonElement Arguments);
}