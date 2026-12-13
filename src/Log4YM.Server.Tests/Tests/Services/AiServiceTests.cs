using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Log4YM.Contracts.Api;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Services;
using Xunit;
using Xunit.Sdk;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class AiServiceTests
{
    private readonly Mock<ISettingsRepository> _settingsRepoMock = new();
    private readonly Mock<IQsoService> _qsoServiceMock = new();
    private readonly Mock<IQrzService> _qrzServiceMock = new();
    private readonly Mock<IHttpClientFactory> _httpClientFactoryMock = new();
    private readonly Mock<ILogger<AiService>> _loggerMock = new();

    private AiService CreateService(HttpClient httpClient)
    {
        _httpClientFactoryMock
            .Setup(f => f.CreateClient("AI"))
            .Returns(httpClient);

        return new AiService(
            _settingsRepoMock.Object,
            _qsoServiceMock.Object,
            _qrzServiceMock.Object,
            _httpClientFactoryMock.Object,
            _loggerMock.Object);
    }

    private void SetupSettingsWithAi(string provider = "anthropic", string apiKey = "test-key", string model = "claude-sonnet-4-5-20250929")
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<string>()))
            .ReturnsAsync(new UserSettings
            {
                Station = new StationSettings { Callsign = "EI2KK" },
                Ai = new AiSettings
                {
                    Provider = provider,
                    ApiKey = apiKey,
                    Model = model,
                    IncludeQrzProfile = true,
                    IncludeQsoHistory = true
                }
            });
    }

    private void SetupEmptyQsoHistory()
    {
        _qsoServiceMock.Setup(s => s.GetQsosAsync(It.IsAny<QsoSearchRequest>()))
            .ReturnsAsync(new PaginatedQsoResponse(
                Items: Enumerable.Empty<QsoResponse>(),
                TotalCount: 0,
                Page: 1,
                PageSize: 10,
                TotalPages: 0));
    }

    private static HttpClient CreateMockHttpClient(HttpStatusCode statusCode, string responseBody)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = statusCode,
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            });

        return new HttpClient(handler.Object);
    }

    #region GenerateTalkPointsAsync

    [Fact]
    public async Task GenerateTalkPointsAsync_WithAnthropicProvider_CallsAnthropicApi()
    {
        SetupSettingsWithAi("anthropic", "test-api-key");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "- Talk about their location\n- Discuss band conditions\n- Ask about their setup" } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.Should().NotBeNull();
        result.Callsign.Should().Be("W1AW");
        result.TalkPoints.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GenerateTalkPointsAsync_WithOpenAiProvider_CallsOpenAiApi()
    {
        SetupSettingsWithAi("openai", "test-openai-key", "gpt-4");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        var openAiResponse = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = "1. Mention propagation\n2. Ask about antenna" } } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, openAiResponse);
        var service = CreateService(httpClient);

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.Should().NotBeNull();
        result.TalkPoints.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GenerateTalkPointsAsync_NoApiKey_ThrowsInvalidOperation()
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<string>()))
            .ReturnsAsync(new UserSettings
            {
                Station = new StationSettings { Callsign = "EI2KK" },
                Ai = new AiSettings { ApiKey = "" }
            });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, "{}");
        var service = CreateService(httpClient);

        var act = () => service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*API key*not configured*");
    }

    [Fact]
    public async Task GenerateTalkPointsAsync_WithPreviousQsos_IncludesInContext()
    {
        SetupSettingsWithAi();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        _qsoServiceMock.Setup(s => s.GetQsosAsync(It.IsAny<QsoSearchRequest>()))
            .ReturnsAsync(new PaginatedQsoResponse(
                Items: new[]
                {
                    new QsoResponse("1", "W1AW", DateTime.UtcNow, "1430", null, "20m", "SSB",
                        14200, "59", "57", null, "Great signal!", DateTime.UtcNow)
                },
                TotalCount: 1,
                Page: 1,
                PageSize: 10,
                TotalPages: 1));

        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "- Mention your previous QSO on 20m" } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.PreviousQsos.Should().HaveCount(1);
        result.PreviousQsos[0].Band.Should().Be("20m");
    }

    [Fact]
    public async Task GenerateTalkPointsAsync_WithQrzProfile_IncludesInContext()
    {
        SetupSettingsWithAi();
        SetupEmptyQsoHistory();

        _qrzServiceMock.Setup(s => s.LookupCallsignAsync("W1AW"))
            .ReturnsAsync(new QrzCallsignInfo(
                "W1AW", "ARRL", "ARRL", null, "Newington", "CT",
                "United States", "FN31", 41.7, -72.7,
                291, 5, 8, null, null, null, null));
        _qrzServiceMock.Setup(s => s.GetBiographyAsync("W1AW"))
            .ReturnsAsync("The ARRL headquarters station.");

        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "- Ask about ARRL events" } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.QrzProfile.Should().NotBeNull();
        result.QrzProfile!.Name.Should().Be("ARRL");
    }

    #endregion

    #region ChatAsync

    [Fact]
    public async Task ChatAsync_ValidRequest_ReturnsResponse()
    {
        SetupSettingsWithAi();
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "W1AW is the ARRL headquarters station in Newington, CT." } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var result = await service.ChatAsync(new ChatRequest("W1AW", "Tell me about this station"));

        result.Should().NotBeNull();
        result.Answer.Should().Contain("ARRL");
    }

    [Fact]
    public async Task ChatAsync_NoApiKey_ThrowsInvalidOperation()
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<string>()))
            .ReturnsAsync(new UserSettings
            {
                Station = new StationSettings { Callsign = "EI2KK" },
                Ai = new AiSettings { ApiKey = "" }
            });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, "{}");
        var service = CreateService(httpClient);

        var act = () => service.ChatAsync(new ChatRequest("W1AW", "Hello"));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ChatAsync_WithConversationHistory_SendsHistory()
    {
        SetupSettingsWithAi();
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "Their grid square is FN31." } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var history = new List<ChatMessage>
        {
            new("user", "What is W1AW?"),
            new("assistant", "W1AW is the ARRL HQ station.")
        };

        var result = await service.ChatAsync(new ChatRequest("W1AW", "What is their grid?", history));

        result.Answer.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region TestApiKeyAsync

    [Fact]
    public async Task TestApiKeyAsync_ValidKey_ReturnsValid()
    {
        var anthropicResponse = JsonSerializer.Serialize(new
        {
            content = new[] { new { text = "OK" } }
        });

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, anthropicResponse);
        var service = CreateService(httpClient);

        var result = await service.TestApiKeyAsync(new TestApiKeyRequest("anthropic", "valid-key", "claude-sonnet-4-5-20250929"));

        result.IsValid.Should().BeTrue();
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task TestApiKeyAsync_InvalidKey_ReturnsInvalid()
    {
        var httpClient = CreateMockHttpClient(HttpStatusCode.Unauthorized, "{\"error\": \"invalid_api_key\"}");
        var service = CreateService(httpClient);

        var result = await service.TestApiKeyAsync(new TestApiKeyRequest("anthropic", "bad-key", "claude-sonnet-4-5-20250929"));

        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task TestApiKeyAsync_UnsupportedProvider_ReturnsInvalid()
    {
        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, "{}");
        var service = CreateService(httpClient);

        var result = await service.TestApiKeyAsync(new TestApiKeyRequest("unsupported", "key", "model"));

        result.IsValid.Should().BeFalse();
    }

    #endregion

    #region Provider Routing

    [Fact]
    public async Task GenerateTalkPointsAsync_UnsupportedProvider_ThrowsInvalidOperation()
    {
        SetupSettingsWithAi("unsupported_provider", "key", "model");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _qrzServiceMock.Setup(s => s.GetBiographyAsync(It.IsAny<string>())).ReturnsAsync((string?)null);

        var httpClient = CreateMockHttpClient(HttpStatusCode.OK, "{}");
        var service = CreateService(httpClient);

        var act = () => service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Unsupported AI provider*");
    }

    #endregion

    #region Request shape

    /// <summary>Records the requests it receives and answers each with the given response.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly string _mediaType;

        public List<(HttpMethod Method, Uri Uri, string? Authorization, string? AnthropicKey, string Body)> Requests { get; } = new();

        public CapturingHandler(HttpStatusCode status, string body, string mediaType = "application/json")
        {
            _status = status;
            _body = body;
            _mediaType = mediaType;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-api-key", out var keys) ? keys.First() : null,
                body));

            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, _mediaType)
            };
        }

        public JsonElement LastBody => JsonDocument.Parse(Requests.Last().Body).RootElement;
    }

    private (AiService Service, CapturingHandler Handler) CreateCapturingService(
        HttpStatusCode status, string body, string mediaType = "application/json")
    {
        var handler = new CapturingHandler(status, body, mediaType);
        return (CreateService(new HttpClient(handler)), handler);
    }

    private void SetupCompatible(string baseUrl = "http://localhost:11434/v1", string apiKey = "", string model = "llama3.2",
        bool includeQsoHistory = true)
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<string>()))
            .ReturnsAsync(new UserSettings
            {
                Station = new StationSettings { Callsign = "EI2KK" },
                Ai = new AiSettings
                {
                    Provider = "openai-compatible",
                    BaseUrl = baseUrl,
                    ApiKey = apiKey,
                    Model = model,
                    IncludeQrzProfile = false,
                    IncludeQsoHistory = includeQsoHistory
                }
            });
    }

    private static string OpenAiCompletion(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

    [Fact]
    public async Task Compatible_PostsToBaseUrlWithMaxTokensAndNoKey()
    {
        SetupCompatible();
        SetupEmptyQsoHistory();
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, OpenAiCompletion("- Ask about their antenna"));

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.TalkPoints.Should().ContainSingle().Which.Should().Be("Ask about their antenna");
        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.ToString().Should().Be("http://localhost:11434/v1/chat/completions");
        request.Authorization.Should().BeNull();
        handler.LastBody.GetProperty("model").GetString().Should().Be("llama3.2");
        handler.LastBody.TryGetProperty("max_tokens", out _).Should().BeTrue();
        handler.LastBody.TryGetProperty("max_completion_tokens", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Compatible_WithApiKey_SendsBearerToken()
    {
        SetupCompatible("https://openrouter.ai/api/v1", apiKey: "sk-or-test", model: "meta-llama/llama-3.1-8b-instruct");
        SetupEmptyQsoHistory();
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, OpenAiCompletion("Hello"));

        await service.ChatAsync(new ChatRequest("W1AW", "Hi"));

        handler.Requests.Single().Uri.ToString().Should().Be("https://openrouter.ai/api/v1/chat/completions");
        handler.Requests.Single().Authorization.Should().Be("Bearer sk-or-test");
    }

    [Fact]
    public async Task Compatible_WithoutBaseUrl_ThrowsInvalidOperation()
    {
        SetupCompatible(baseUrl: "");
        var (service, _) = CreateCapturingService(HttpStatusCode.OK, "{}");

        var act = () => service.ChatAsync(new ChatRequest("W1AW", "Hi"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*endpoint URL*not configured*");
    }

    [Fact]
    public async Task Compatible_WithoutModel_ThrowsInvalidOperation()
    {
        SetupCompatible(model: " ");
        var (service, _) = CreateCapturingService(HttpStatusCode.OK, "{}");

        var act = () => service.ChatAsync(new ChatRequest("W1AW", "Hi"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*model not configured*");
    }

    [Theory]
    [InlineData("http://localhost:11434", "http://localhost:11434/v1")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/v1")]
    [InlineData("localhost:1234/v1/", "http://localhost:1234/v1")]
    [InlineData("http://192.168.1.20:8080/v1/chat/completions", "http://192.168.1.20:8080/v1")]
    [InlineData("http://localhost:8000/v1/models", "http://localhost:8000/v1")]
    [InlineData("https://openrouter.ai/api/v1", "https://openrouter.ai/api/v1")]
    [InlineData("  https://api.groq.com/openai/v1  ", "https://api.groq.com/openai/v1")]
    public void NormalizeBaseUrl_ProducesApiBase(string input, string expected)
    {
        AiService.NormalizeBaseUrl(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://example.com/v1")]
    [InlineData("http://")]
    public void NormalizeBaseUrl_Invalid_Throws(string input)
    {
        var act = () => AiService.NormalizeBaseUrl(input);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task OpenAi_PostsToOpenAiWithMaxCompletionTokens()
    {
        SetupSettingsWithAi("openai", "sk-test", "gpt-5-mini");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, OpenAiCompletion("Hi"));

        await service.ChatAsync(new ChatRequest("W1AW", "Hi"));

        handler.Requests.Single().Uri.ToString().Should().Be("https://api.openai.com/v1/chat/completions");
        handler.Requests.Single().Authorization.Should().Be("Bearer sk-test");
        handler.LastBody.TryGetProperty("max_completion_tokens", out _).Should().BeTrue();
        handler.LastBody.TryGetProperty("max_tokens", out _).Should().BeFalse();
        handler.LastBody.GetProperty("messages")[0].GetProperty("role").GetString().Should().Be("system");
    }

    [Fact]
    public async Task Anthropic_Chat_SendsSystemPromptAsTopLevelField()
    {
        // The Messages API rejects role "system" inside messages
        SetupSettingsWithAi("anthropic", "sk-ant-test");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        var anthropicResponse = JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = "Hi" } } });
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, anthropicResponse);

        var history = new List<ChatMessage> { new("user", "Who?"), new("assistant", "ARRL HQ.") };
        await service.ChatAsync(new ChatRequest("W1AW", "Grid?", history));

        var request = handler.Requests.Single();
        request.Uri.ToString().Should().Be("https://api.anthropic.com/v1/messages");
        request.AnthropicKey.Should().Be("sk-ant-test");
        handler.LastBody.GetProperty("system").GetString().Should().Contain("W1AW");
        var roles = handler.LastBody.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("role").GetString()).ToList();
        roles.Should().Equal("user", "assistant", "user");
        handler.LastBody.TryGetProperty("stream", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Anthropic_TalkPoints_OmitsSystemField()
    {
        SetupSettingsWithAi("anthropic", "sk-ant-test");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        var anthropicResponse = JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = "- One" } } });
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, anthropicResponse);

        await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        handler.LastBody.TryGetProperty("system", out _).Should().BeFalse();
    }

    [Fact]
    public async Task TalkPoints_StripsReasoningModelThinkBlock()
    {
        SetupCompatible(model: "qwen3:8b");
        SetupEmptyQsoHistory();
        var content = "<think>\n- Not a talk point\n- Neither is this\n</think>\n\n- Ask about their 20m antenna\n- Mention the contest";
        var (service, _) = CreateCapturingService(HttpStatusCode.OK, OpenAiCompletion(content));

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.TalkPoints.Should().Equal("Ask about their 20m antenna", "Mention the contest");
        result.GeneratedText.Should().NotContain("think");
    }

    [Fact]
    public async Task IncludeQsoHistoryOff_DoesNotReadLog()
    {
        SetupCompatible(includeQsoHistory: false);
        var (service, _) = CreateCapturingService(HttpStatusCode.OK, OpenAiCompletion("- One"));

        var result = await service.GenerateTalkPointsAsync(new GenerateTalkPointsRequest("W1AW"));

        result.PreviousQsos.Should().BeEmpty();
        _qsoServiceMock.Verify(s => s.GetQsosAsync(It.IsAny<QsoSearchRequest>()), Times.Never);
    }

    #endregion

    #region Streaming

    private static string Sse(params string[] events) =>
        string.Concat(events.Select(e => $"data: {e}\n\n"));

    private static string OpenAiDelta(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content } } } });

    [Fact]
    public async Task Compatible_Stream_YieldsTokensAndHidesThinkSplitAcrossChunks()
    {
        SetupCompatible(model: "qwen3:8b");
        SetupEmptyQsoHistory();
        var body = Sse(
            OpenAiDelta("<th"), OpenAiDelta("ink>reasoning "), OpenAiDelta("more</thi"), OpenAiDelta("nk>\n\n"),
            OpenAiDelta("W1AW is "), OpenAiDelta("the ARRL station."), "[DONE]");
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, body, "text/event-stream");

        var tokens = new List<string>();
        await foreach (var token in service.ChatStreamAsync(new ChatRequest("W1AW", "Who?")))
            tokens.Add(token);

        string.Concat(tokens).Should().Be("W1AW is the ARRL station.");
        handler.LastBody.GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Anthropic_Stream_YieldsTextDeltas()
    {
        SetupSettingsWithAi("anthropic", "sk-ant-test");
        SetupEmptyQsoHistory();
        _qrzServiceMock.Setup(s => s.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        var body = Sse(
            JsonSerializer.Serialize(new { type = "message_start" }),
            JsonSerializer.Serialize(new { type = "content_block_delta", delta = new { type = "text_delta", text = "Hello " } }),
            JsonSerializer.Serialize(new { type = "content_block_delta", delta = new { type = "text_delta", text = "there" } }),
            JsonSerializer.Serialize(new { type = "message_stop" }));
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, body, "text/event-stream");

        var tokens = new List<string>();
        await foreach (var token in service.ChatStreamAsync(new ChatRequest("W1AW", "Hi")))
            tokens.Add(token);

        string.Concat(tokens).Should().Be("Hello there");
        handler.LastBody.TryGetProperty("system", out _).Should().BeTrue();
    }

    #endregion

    #region Errors and model listing

    [Fact]
    public async Task TestApiKeyAsync_Compatible_SurfacesServerErrorMessage()
    {
        var (service, _) = CreateCapturingService(HttpStatusCode.NotFound, "{\"error\":\"model \\\"llama9\\\" not found, try pulling it first\"}");

        var result = await service.TestApiKeyAsync(
            new TestApiKeyRequest("openai-compatible", "", "llama9", "http://localhost:11434"));

        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("404").And.Contain("llama9").And.Contain("not found");
    }

    [Fact]
    public async Task TestApiKeyAsync_OpenAi_SurfacesNestedErrorMessage()
    {
        var error = JsonSerializer.Serialize(new { error = new { message = "Incorrect API key provided", type = "invalid_request_error" } });
        var (service, _) = CreateCapturingService(HttpStatusCode.Unauthorized, error);

        var result = await service.TestApiKeyAsync(new TestApiKeyRequest("openai", "bad", "gpt-5-mini"));

        result.ErrorMessage.Should().Contain("401").And.Contain("Incorrect API key provided");
    }

    [Fact]
    public async Task ListModelsAsync_Compatible_ReturnsSortedIds()
    {
        var models = JsonSerializer.Serialize(new
        {
            @object = "list",
            data = new[] { new { id = "qwen3:8b" }, new { id = "Gemma3:4b" }, new { id = "llama3.2:latest" } }
        });
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, models);

        var result = await service.ListModelsAsync(new ListAiModelsRequest("openai-compatible", null, "localhost:11434"));

        result.ErrorMessage.Should().BeNull();
        result.Models.Should().Equal("Gemma3:4b", "llama3.2:latest", "qwen3:8b");
        handler.Requests.Single().Method.Should().Be(HttpMethod.Get);
        handler.Requests.Single().Uri.ToString().Should().Be("http://localhost:11434/v1/models");
    }

    [Fact]
    public async Task ListModelsAsync_Unreachable_ReturnsError()
    {
        var (service, _) = CreateCapturingService(HttpStatusCode.BadGateway, "upstream down");

        var result = await service.ListModelsAsync(new ListAiModelsRequest("openai-compatible", null, "http://localhost:1234/v1"));

        result.Models.Should().BeEmpty();
        result.ErrorMessage.Should().Contain("502").And.Contain("upstream down");
    }

    [Fact]
    public async Task ListModelsAsync_OpenAiWithoutKey_ReturnsError()
    {
        var (service, handler) = CreateCapturingService(HttpStatusCode.OK, "{}");

        var result = await service.ListModelsAsync(new ListAiModelsRequest("openai"));

        result.ErrorMessage.Should().Contain("API key");
        handler.Requests.Should().BeEmpty();
    }

    #endregion
}

/// <summary>
/// Live AI tests that make real API calls. Only run when AI_LIVE_TESTS=true.
/// These are gated behind environment variables to avoid CI costs.
/// </summary>
[Trait("Category", "LiveAI")]
public class AiServiceLiveTests
{
    private static bool IsEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("AI_LIVE_TESTS"),
            "true",
            StringComparison.OrdinalIgnoreCase);

    private static string? GetAnthropicApiKey =>
        Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

    private static string? GetOpenAiApiKey =>
        Environment.GetEnvironmentVariable("OPENAI_API_KEY");

    [SkippableFact]
    public async Task LiveAnthropicApi_TestApiKey_ReturnsValid()
    {
        Skip.IfNot(IsEnabled, "AI_LIVE_TESTS not enabled");
        var apiKey = GetAnthropicApiKey;
        Skip.If(string.IsNullOrEmpty(apiKey), "ANTHROPIC_API_KEY not set");

        var settingsRepo = new Mock<ISettingsRepository>();
        var qsoService = new Mock<IQsoService>();
        var qrzService = new Mock<IQrzService>();
        var logger = new Mock<ILogger<AiService>>();

        var httpClientFactory = new Mock<IHttpClientFactory>();
        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Log4YM-Tests/1.0");
        httpClientFactory.Setup(f => f.CreateClient("AI")).Returns(httpClient);

        var service = new AiService(
            settingsRepo.Object, qsoService.Object, qrzService.Object,
            httpClientFactory.Object, logger.Object);

        var result = await service.TestApiKeyAsync(
            new TestApiKeyRequest("anthropic", apiKey!, "claude-sonnet-4-5-20250929"));

        result.IsValid.Should().BeTrue();
    }

    [SkippableFact]
    public async Task LiveOpenAiApi_TestApiKey_ReturnsValid()
    {
        Skip.IfNot(IsEnabled, "AI_LIVE_TESTS not enabled");
        var apiKey = GetOpenAiApiKey;
        Skip.If(string.IsNullOrEmpty(apiKey), "OPENAI_API_KEY not set");

        var settingsRepo = new Mock<ISettingsRepository>();
        var qsoService = new Mock<IQsoService>();
        var qrzService = new Mock<IQrzService>();
        var logger = new Mock<ILogger<AiService>>();

        var httpClientFactory = new Mock<IHttpClientFactory>();
        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Log4YM-Tests/1.0");
        httpClientFactory.Setup(f => f.CreateClient("AI")).Returns(httpClient);

        var service = new AiService(
            settingsRepo.Object, qsoService.Object, qrzService.Object,
            httpClientFactory.Object, logger.Object);

        var result = await service.TestApiKeyAsync(
            new TestApiKeyRequest("openai", apiKey!, "gpt-4o-mini"));

        result.IsValid.Should().BeTrue();
    }
}
