using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoiceAssistant.Models;

namespace VoiceAssistant.Services;

public sealed class OllamaChatClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public OllamaChatClient(HttpClient? httpClient = null, string model = "qwen3:8b")
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("http://localhost:11434/"),
            Timeout = TimeSpan.FromMinutes(2)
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

    public async Task<string> GetReplyAsync(IReadOnlyList<ChatMessage> conversation,
        string userMessage,
        string model,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("Choose an installed Ollama model first.", nameof(model));
        }

        model = model.Trim();
        var messages = conversation.Append(new ChatMessage("user", userMessage)).ToArray();
        var request = new
        {
            model,
            messages,
            stream = false,
            think = false
        };

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsJsonAsync("api/chat", request, JsonOptions, cancellationToken);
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
                    $"Ollama returned HTTP {(int)response.StatusCode}: {detail ?? "unknown error"}. " +
                    $"Check that the '{model}' model is installed (ollama pull {model}).");
            }

            if (!string.IsNullOrWhiteSpace(result?.Error))
            {
                throw new InvalidOperationException(
                    $"Ollama reported: {result.Error}. Check that the '{model}' model is installed (ollama pull {model}).");
            }

            var content = result?.Message?.Content?.Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new InvalidOperationException("Ollama returned an empty reply. Try sending your message again.");
            }

            return content;
        }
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
    }
}