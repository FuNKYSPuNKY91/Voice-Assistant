using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;
using VoiceAssistant.Models;
using VoiceAssistant.Services;

namespace VoiceAssistant.Tests;

public sealed class OllamaChatClientTests
{
    [Fact]
    public async Task GetInstalledModelsAsync_ReturnsDistinctInstalledModelNames()
    {
        string? requestPath = null;
        var handler = new StubHttpMessageHandler(request =>
        {
            requestPath = request.RequestUri?.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"models\":[{\"name\":\"qwen3:8b\"},{\"name\":\"qwen3.5:4b\"},{\"name\":\"qwen3:8b\"}]}",
                    Encoding.UTF8,
                    "application/json")
            };
        });
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        var models = await ollama.GetInstalledModelsAsync();

        Assert.Equal("/api/tags", requestPath);
        Assert.Equal(["qwen3:8b", "qwen3.5:4b"], models);
    }

    [Fact]
    public async Task GetInstalledModelsAsync_WhenNoModelsAreInstalled_ReturnsEmptyList()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"models\":[]}", Encoding.UTF8, "application/json")
        });
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        var models = await ollama.GetInstalledModelsAsync();

        Assert.Empty(models);
    }

    [Fact]
    public async Task GetInstalledModelsAsync_WhenOllamaReturnsAnError_ProvidesRefreshGuidance()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ollama.GetInstalledModelsAsync());

        Assert.Contains("listing installed models", exception.Message);
        Assert.Contains("Refresh", exception.Message);
    }

    [Fact]
    public async Task GetReplyAsync_UsesTheSelectedModel()
    {
        string? requestBody = null;
        var handler = new StubHttpMessageHandler(request =>
        {
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"message\":{\"content\":\"Hello\"}}", Encoding.UTF8, "application/json")
            };
        });
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        await ollama.GetReplyAsync([], "Hello", "qwen3.5:4b");

        using var payload = JsonDocument.Parse(requestBody!);
        Assert.Equal("qwen3.5:4b", payload.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task GetReplyAsync_SendsConversationAndReturnsAssistantContent()
    {
        using var server = new LocalOllamaServer("{\"message\":{\"content\":\"Hello from Qwen\"}}");
        using var httpClient = new HttpClient { BaseAddress = server.BaseAddress };
        using var ollama = new OllamaChatClient(httpClient);

        var reply = await ollama.GetReplyAsync([new ChatMessage("user", "Earlier question"), new ChatMessage("assistant", "Earlier answer")], "New question", "qwen3:8b");

        Assert.Equal("Hello from Qwen", reply);
        using var payload = JsonDocument.Parse(await server.RequestBody);
        var root = payload.RootElement;
        Assert.Equal("qwen3:8b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.Equal(3, root.GetProperty("messages").GetArrayLength());
        Assert.Equal("New question", root.GetProperty("messages")[2].GetProperty("content").GetString());
    }

    [Fact]
    public async Task GetReplyAsync_WhenModelIsMissing_ProvidesPullCommand()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"error\":\"model 'qwen3:8b' not found\"}", Encoding.UTF8, "application/json")
        });
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ollama.GetReplyAsync([], "Hello", "qwen3:8b"));

        Assert.Contains("ollama pull qwen3:8b", exception.Message);
        Assert.Contains("model 'qwen3:8b' not found", exception.Message);
    }

    [Fact]
    public async Task GetReplyAsync_WhenOllamaIsUnavailable_GivesStartupGuidance()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Connection refused"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        using var ollama = new OllamaChatClient(httpClient);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ollama.GetReplyAsync([], "Hello", "qwen3:8b"));

        Assert.Contains("Start Ollama", exception.Message);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }

    private sealed class LocalOllamaServer : IDisposable
    {
        private readonly TcpListener _listener;

        public LocalOllamaServer(string responseBody)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseAddress = new Uri($"http://127.0.0.1:{port}/");
            RequestBody = Task.Run(async () =>
            {
                using var client = await _listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var headerBytes = new List<byte>();
                var currentByte = new byte[1];
                while (headerBytes.Count < 4 || !headerBytes.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray()))
                {
                    if (await stream.ReadAsync(currentByte) == 0)
                    {
                        throw new IOException("The local test client closed before sending HTTP headers.");
                    }

                    headerBytes.Add(currentByte[0]);
                }

                var headers = Encoding.ASCII.GetString(headerBytes.ToArray());
                var headerLines = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                byte[] requestBytes;
                if (headerLines.Any(line => line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                                            line.Contains("chunked", StringComparison.OrdinalIgnoreCase)))
                {
                    using var body = new MemoryStream();
                    while (true)
                    {
                        var chunkSize = Convert.ToInt32(await ReadLineAsync(stream), 16);
                        if (chunkSize == 0)
                        {
                            while (!string.IsNullOrEmpty(await ReadLineAsync(stream)))
                            {
                            }

                            break;
                        }

                        var chunk = new byte[chunkSize];
                        await ReadExactlyAsync(stream, chunk);
                        body.Write(chunk);
                        _ = await ReadLineAsync(stream);
                    }

                    requestBytes = body.ToArray();
                }
                else
                {
                    var contentLength = headerLines
                        .First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        .Split(':', 2)[1].Trim();
                    requestBytes = new byte[int.Parse(contentLength)];
                    await ReadExactlyAsync(stream, requestBytes);
                }

                var responseBytes = Encoding.UTF8.GetBytes(responseBody);
                var responseHeaders = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {responseBytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(responseHeaders);
                await stream.WriteAsync(responseBytes);
                await stream.FlushAsync();
                return Encoding.UTF8.GetString(requestBytes);
            });
        }

        public Uri BaseAddress { get; }
        public Task<string> RequestBody { get; }

        public void Dispose() => _listener.Stop();

        private static async Task<string> ReadLineAsync(NetworkStream stream)
        {
            var lineBytes = new List<byte>();
            var currentByte = new byte[1];
            while (true)
            {
                await ReadExactlyAsync(stream, currentByte);
                if (currentByte[0] == '\r')
                {
                    await ReadExactlyAsync(stream, currentByte);
                    if (currentByte[0] == '\n')
                    {
                        return Encoding.ASCII.GetString(lineBytes.ToArray());
                    }
                }

                lineBytes.Add(currentByte[0]);
            }
        }

        private static async Task ReadExactlyAsync(NetworkStream stream, byte[] buffer)
        {
            var totalBytesRead = 0;
            while (totalBytesRead < buffer.Length)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(totalBytesRead));
                if (bytesRead == 0)
                {
                    throw new IOException("The local test client closed before sending the full HTTP request.");
                }

                totalBytesRead += bytesRead;
            }
        }
    }
}