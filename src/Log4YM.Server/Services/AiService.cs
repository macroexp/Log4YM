using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Log4YM.Contracts.Api;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;

namespace Log4YM.Server.Services;

public class AiService : IAiService
{
    public const string ProviderAnthropic = "anthropic";
    public const string ProviderOpenAi = "openai";
    public const string ProviderOpenAiCompatible = "openai-compatible";

    private const string AnthropicBaseUrl = "https://api.anthropic.com/v1";
    private const string OpenAiBaseUrl = "https://api.openai.com/v1";

    private const int MaxTokens = 1024;
    // Local reasoning models can spend over 1024 tokens thinking before they answer
    private const int CompatibleMaxTokens = 4096;

    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ISettingsRepository _settingsRepository;
    private readonly IQsoService _qsoService;
    private readonly IQrzService _qrzService;
    private readonly HttpClient _httpClient;
    private readonly ILogger<AiService> _logger;

    public AiService(
        ISettingsRepository settingsRepository,
        IQsoService qsoService,
        IQrzService qrzService,
        IHttpClientFactory httpClientFactory,
        ILogger<AiService> logger)
    {
        _settingsRepository = settingsRepository;
        _qsoService = qsoService;
        _qrzService = qrzService;
        _httpClient = httpClientFactory.CreateClient("AI");
        _logger = logger;
    }

    public async Task<GenerateTalkPointsResponse> GenerateTalkPointsAsync(GenerateTalkPointsRequest request)
    {
        var settings = await _settingsRepository.GetAsync() ?? new UserSettings();
        var aiSettings = settings.Ai;
        EnsureConfigured(aiSettings);

        // Gather context data
        var previousQsos = aiSettings.IncludeQsoHistory
            ? await GetPreviousQsosAsync(request.Callsign)
            : new List<PreviousQsoSummary>();
        var qrzProfile = aiSettings.IncludeQrzProfile
            ? await GetQrzProfileAsync(request.Callsign)
            : null;

        // Build prompt
        var context = BuildTalkPointsContext(
            settings.Station.Callsign,
            request.Callsign,
            previousQsos,
            qrzProfile,
            request.CurrentBand,
            request.CurrentMode
        );

        // Call LLM
        var response = await CallLlmAsync(aiSettings, context);

        // Parse response
        var talkPoints = ParseTalkPoints(response);

        return new GenerateTalkPointsResponse(
            request.Callsign,
            previousQsos,
            qrzProfile,
            talkPoints,
            response
        );
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request)
    {
        var settings = await _settingsRepository.GetAsync() ?? new UserSettings();
        var aiSettings = settings.Ai;
        EnsureConfigured(aiSettings);

        var messages = await BuildChatMessagesAsync(settings, request);
        var response = await CallLlmWithMessagesAsync(aiSettings, messages);

        return new ChatResponse(response);
    }

    public async IAsyncEnumerable<string> ChatStreamAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var settings = await _settingsRepository.GetAsync() ?? new UserSettings();
        var aiSettings = settings.Ai;
        EnsureConfigured(aiSettings);

        var messages = await BuildChatMessagesAsync(settings, request);

        await foreach (var token in StreamLlmAsync(aiSettings, messages, cancellationToken))
        {
            yield return token;
        }
    }

    public async Task<TestApiKeyResponse> TestApiKeyAsync(TestApiKeyRequest request)
    {
        try
        {
            var settings = new AiSettings
            {
                Provider = request.Provider,
                ApiKey = request.ApiKey,
                Model = request.Model,
                BaseUrl = request.BaseUrl
            };
            EnsureConfigured(settings);

            await CallLlmAsync(settings, "Reply with 'OK' if you can read this.");

            return new TestApiKeyResponse(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI connection test failed");
            return new TestApiKeyResponse(false, ex.Message);
        }
    }

    public async Task<ListAiModelsResponse> ListModelsAsync(ListAiModelsRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = new AiSettings
            {
                Provider = request.Provider,
                ApiKey = request.ApiKey,
                BaseUrl = request.BaseUrl
            };

            var provider = NormalizeProvider(settings.Provider);
            if (provider != ProviderOpenAiCompatible && string.IsNullOrWhiteSpace(settings.ApiKey))
                throw new InvalidOperationException("AI API key not configured");

            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, $"{GetBaseUrl(settings)}/models");
            AddAuthHeaders(httpRequest, settings);

            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var models = JsonSerializer.Deserialize<ModelListResponse>(json)?.Data?
                .Select(m => m.Id)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct()
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<string>();

            return new ListAiModelsResponse(models);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Listing AI models failed");
            return new ListAiModelsResponse(new List<string>(), ex.Message);
        }
    }

    /// <summary>
    /// Turns what a user typed for an OpenAI-compatible endpoint into the API base URL:
    /// adds http:// when no scheme is given, adds /v1 to a bare host, and trims a
    /// trailing slash or /chat/completions.
    /// </summary>
    public static string NormalizeBaseUrl(string? baseUrl)
    {
        var value = baseUrl?.Trim() ?? string.Empty;
        if (value.Length == 0)
            throw new InvalidOperationException("AI endpoint URL not configured");

        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"AI endpoint URL is not a valid http:// or https:// URL: {baseUrl}");
        }

        value = value.TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/models" })
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                value = value[..^suffix.Length].TrimEnd('/');
        }

        if (uri.AbsolutePath is "" or "/")
            value += "/v1";

        return value;
    }

    private static string NormalizeProvider(string? provider) =>
        provider?.Trim().ToLowerInvariant() ?? string.Empty;

    private static void EnsureConfigured(AiSettings settings)
    {
        switch (NormalizeProvider(settings.Provider))
        {
            case ProviderAnthropic:
            case ProviderOpenAi:
                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                    throw new InvalidOperationException("AI API key not configured");
                break;
            case ProviderOpenAiCompatible:
                NormalizeBaseUrl(settings.BaseUrl); // throws if missing or invalid
                if (string.IsNullOrWhiteSpace(settings.Model))
                    throw new InvalidOperationException("AI model not configured");
                break;
            default:
                throw new InvalidOperationException($"Unsupported AI provider: {settings.Provider}");
        }
    }

    private static string GetBaseUrl(AiSettings settings) => NormalizeProvider(settings.Provider) switch
    {
        ProviderAnthropic => AnthropicBaseUrl,
        ProviderOpenAi => OpenAiBaseUrl,
        ProviderOpenAiCompatible => NormalizeBaseUrl(settings.BaseUrl),
        _ => throw new InvalidOperationException($"Unsupported AI provider: {settings.Provider}")
    };

    private static void AddAuthHeaders(HttpRequestMessage request, AiSettings settings)
    {
        if (NormalizeProvider(settings.Provider) == ProviderAnthropic)
        {
            request.Headers.Add("x-api-key", settings.ApiKey);
            request.Headers.Add("anthropic-version", "2023-06-01");
        }
        else if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            // Local servers usually need no key; send one only when it's set
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        }
    }

    /// <summary>
    /// Like EnsureSuccessStatusCode, but keeps the provider's error message
    /// (e.g. "model 'llama3' not found") so the user can see what went wrong.
    /// </summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        if (response.IsSuccessStatusCode) return;

        string? detail = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            detail = ExtractErrorMessage(body);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Body unreadable; report the status alone
        }

        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();
        var message = string.IsNullOrWhiteSpace(detail)
            ? $"AI provider returned {status}"
            : $"AI provider returned {status}: {detail}";
        throw new HttpRequestException(message, null, response.StatusCode);
    }

    private static string? ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error))
            {
                // OpenAI and Anthropic: {"error": {"message": "..."}}; Ollama: {"error": "..."}
                if (error.ValueKind == JsonValueKind.String)
                    return error.GetString();
                if (error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String)
                    return message.GetString();
            }
        }
        catch (JsonException)
        {
            // Not JSON; fall through to the raw text
        }

        var text = body.Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    private async Task<List<LlmMessage>> BuildChatMessagesAsync(UserSettings settings, ChatRequest request)
    {
        var aiSettings = settings.Ai;
        var previousQsos = aiSettings.IncludeQsoHistory
            ? await GetPreviousQsosAsync(request.Callsign)
            : new List<PreviousQsoSummary>();
        var qrzProfile = aiSettings.IncludeQrzProfile
            ? await GetQrzProfileAsync(request.Callsign)
            : null;

        return BuildChatMessages(
            settings.Station.Callsign,
            request.Callsign,
            previousQsos,
            qrzProfile,
            request.Question,
            request.ConversationHistory
        );
    }

    private async Task<List<PreviousQsoSummary>> GetPreviousQsosAsync(string callsign)
    {
        var searchRequest = new QsoSearchRequest(
            Callsign: callsign,
            Name: null,
            Band: null,
            Mode: null,
            FromDate: null,
            ToDate: null,
            Limit: 10,
            Skip: 0
        );

        var result = await _qsoService.GetQsosAsync(searchRequest);

        return result.Items
            .OrderByDescending(q => q.QsoDate)
            .Select(q => new PreviousQsoSummary(
                q.QsoDate.ToString("yyyy-MM-dd"),
                q.Band,
                q.Mode,
                q.RstSent,
                q.RstRcvd,
                q.Comment
            ))
            .ToList();
    }

    private async Task<QrzProfileSummary?> GetQrzProfileAsync(string callsign)
    {
        try
        {
            var profile = await _qrzService.LookupCallsignAsync(callsign);
            if (profile == null) return null;

            // Fetch biography in parallel with building the basic profile
            var bioText = await _qrzService.GetBiographyAsync(callsign);

            // Build bio combining email and biography text
            var bioParts = new List<string>();
            if (!string.IsNullOrEmpty(profile.Email))
                bioParts.Add($"Email: {profile.Email}");
            if (!string.IsNullOrEmpty(bioText))
                bioParts.Add(bioText);

            var bio = bioParts.Count > 0 ? string.Join("\n", bioParts) : null;

            return new QrzProfileSummary(
                profile.Name,
                $"{profile.City}, {profile.State}, {profile.Country}".Trim(' ', ','),
                profile.Grid,
                bio,
                null
            );
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get QRZ profile for {Callsign}", callsign);
            return null;
        }
    }

    private string BuildTalkPointsContext(
        string myCallsign,
        string theirCallsign,
        List<PreviousQsoSummary> previousQsos,
        QrzProfileSummary? qrzProfile,
        string? currentBand,
        string? currentMode)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are a ham radio operating assistant. Generate concise, practical talk points for a QSO.");
        sb.AppendLine();
        sb.AppendLine($"My callsign: {myCallsign}");
        sb.AppendLine($"Their callsign: {theirCallsign}");

        if (!string.IsNullOrEmpty(currentBand))
            sb.AppendLine($"Current band: {currentBand}");
        if (!string.IsNullOrEmpty(currentMode))
            sb.AppendLine($"Current mode: {currentMode}");

        if (qrzProfile != null)
        {
            sb.AppendLine();
            sb.AppendLine("Their QRZ Profile:");
            if (!string.IsNullOrEmpty(qrzProfile.Name))
                sb.AppendLine($"  Name: {qrzProfile.Name}");
            if (!string.IsNullOrEmpty(qrzProfile.Location))
                sb.AppendLine($"  Location: {qrzProfile.Location}");
            if (!string.IsNullOrEmpty(qrzProfile.Grid))
                sb.AppendLine($"  Grid: {qrzProfile.Grid}");
            if (!string.IsNullOrEmpty(qrzProfile.Bio))
            {
                sb.AppendLine();
                sb.AppendLine("Their QRZ Biography (equipment, interests, station details):");
                sb.AppendLine(qrzProfile.Bio);
            }
        }

        if (previousQsos.Any())
        {
            sb.AppendLine();
            sb.AppendLine($"Previous QSOs with {theirCallsign} ({previousQsos.Count}):");
            foreach (var qso in previousQsos.Take(5))
            {
                sb.Append($"  - {qso.QsoDate} on {qso.Band} {qso.Mode}");
                if (!string.IsNullOrEmpty(qso.Comment))
                    sb.Append($" — \"{qso.Comment}\"");
                sb.AppendLine();
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine($"No previous QSOs with {theirCallsign}.");
        }

        sb.AppendLine();
        sb.AppendLine("Generate 3-5 natural talk points. Each point should be a complete sentence suggesting what to mention during the contact. Focus on personal connections, previous conversations, and shared interests.");

        return sb.ToString();
    }

    private List<LlmMessage> BuildChatMessages(
        string myCallsign,
        string theirCallsign,
        List<PreviousQsoSummary> previousQsos,
        QrzProfileSummary? qrzProfile,
        string question,
        List<ChatMessage>? conversationHistory)
    {
        var messages = new List<LlmMessage>();

        // System message with context
        var systemContent = new StringBuilder();
        systemContent.AppendLine($"You are a ham radio operating assistant helping {myCallsign} with information about {theirCallsign}.");

        if (qrzProfile != null)
        {
            systemContent.AppendLine($"\nTheir profile: {qrzProfile.Name}, {qrzProfile.Location}, Grid: {qrzProfile.Grid}");
            if (!string.IsNullOrEmpty(qrzProfile.Bio))
            {
                systemContent.AppendLine($"\nTheir QRZ biography (equipment, interests, station details):\n{qrzProfile.Bio}");
            }
        }

        if (previousQsos.Any())
        {
            systemContent.AppendLine($"\nPrevious QSOs: {previousQsos.Count} contacts");
            foreach (var qso in previousQsos.Take(3))
            {
                systemContent.Append($"- {qso.QsoDate} {qso.Band} {qso.Mode}");
                if (!string.IsNullOrEmpty(qso.Comment))
                    systemContent.Append($" ({qso.Comment})");
                systemContent.AppendLine();
            }
        }

        messages.Add(new LlmMessage("system", systemContent.ToString()));

        // Add conversation history
        if (conversationHistory != null)
        {
            foreach (var msg in conversationHistory)
            {
                messages.Add(new LlmMessage(msg.Role, msg.Content));
            }
        }

        // Add current question
        messages.Add(new LlmMessage("user", question));

        return messages;
    }

    private async Task<string> CallLlmAsync(AiSettings settings, string prompt)
    {
        var messages = new List<LlmMessage> { new("user", prompt) };
        return await CallLlmWithMessagesAsync(settings, messages);
    }

    private async Task<string> CallLlmWithMessagesAsync(AiSettings settings, List<LlmMessage> messages)
    {
        using var httpRequest = BuildLlmRequest(settings, messages, stream: false);
        using var response = await _httpClient.SendAsync(httpRequest);
        await EnsureSuccessAsync(response);

        var responseJson = await response.Content.ReadAsStringAsync();

        string? text;
        if (NormalizeProvider(settings.Provider) == ProviderAnthropic)
        {
            var responseObj = JsonSerializer.Deserialize<AnthropicResponse>(responseJson);
            text = responseObj?.Content?.FirstOrDefault(c => c.Type is null or "text")?.Text;
        }
        else
        {
            var responseObj = JsonSerializer.Deserialize<OpenAiResponse>(responseJson);
            text = responseObj?.Choices?.FirstOrDefault()?.Message?.Content;
        }

        text = text is null ? null : ThinkBlockFilter.Strip(text);
        return string.IsNullOrWhiteSpace(text) ? "No response from AI" : text;
    }

    /// <summary>
    /// Builds the HTTP request for one completion. Anthropic takes the system prompt as a
    /// top-level field; OpenAI-style APIs take it as the first message.
    /// </summary>
    private static HttpRequestMessage BuildLlmRequest(AiSettings settings, List<LlmMessage> messages, bool stream)
    {
        var provider = NormalizeProvider(settings.Provider);
        var baseUrl = GetBaseUrl(settings);
        object body;
        string path;

        if (provider == ProviderAnthropic)
        {
            var system = string.Join("\n\n", messages
                .Where(m => m.Role == "system")
                .Select(m => m.Content));

            body = new AnthropicRequest(
                settings.Model,
                MaxTokens,
                string.IsNullOrEmpty(system) ? null : system,
                messages.Where(m => m.Role != "system").ToList(),
                stream ? true : null);
            path = "/messages";
        }
        else
        {
            // OpenAI's current API wants max_completion_tokens; most compatible servers
            // (Ollama, LM Studio, llama.cpp) only understand max_tokens
            var request = new Dictionary<string, object>
            {
                ["model"] = settings.Model ?? string.Empty,
                ["messages"] = messages
            };
            if (provider == ProviderOpenAi)
                request["max_completion_tokens"] = MaxTokens;
            else
                request["max_tokens"] = CompatibleMaxTokens;
            if (stream)
                request["stream"] = true;

            body = request;
            path = "/chat/completions";
        }

        var json = JsonSerializer.Serialize(body, RequestJsonOptions);
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, baseUrl + path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        AddAuthHeaders(httpRequest, settings);
        return httpRequest;
    }

    private async IAsyncEnumerable<string> StreamLlmAsync(
        AiSettings settings, List<LlmMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var isAnthropic = NormalizeProvider(settings.Provider) == ProviderAnthropic;

        using var httpRequest = BuildLlmRequest(settings, messages, stream: true);
        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var filter = new ThinkBlockFilter();

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
        {
            if (cancellationToken.IsCancellationRequested) yield break;
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].TrimStart();
            if (data == "[DONE]")
                break;

            var (token, stop) = isAnthropic ? ParseAnthropicEvent(data) : ParseOpenAiChunk(data);

            if (!string.IsNullOrEmpty(token))
            {
                var visible = filter.Push(token);
                if (visible.Length > 0)
                    yield return visible;
            }

            if (stop) break;
        }

        var rest = filter.Flush();
        if (rest.Length > 0)
            yield return rest;
    }

    private static (string? Token, bool Stop) ParseAnthropicEvent(string data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var type = doc.RootElement.GetProperty("type").GetString();

            if (type == "content_block_delta" &&
                doc.RootElement.GetProperty("delta").TryGetProperty("text", out var text))
                return (text.GetString(), false);
            if (type == "message_stop")
                return (null, true);
            if (type == "error")
            {
                var message = doc.RootElement.TryGetProperty("error", out var error) &&
                              error.TryGetProperty("message", out var msg)
                    ? msg.GetString()
                    : "unknown error";
                throw new HttpRequestException($"AI provider stream error: {message}");
            }
        }
        catch (JsonException)
        {
            // Skip malformed JSON lines
        }
        catch (KeyNotFoundException)
        {
            // Skip events without the expected shape
        }

        return (null, false);
    }

    private static (string? Token, bool Stop) ParseOpenAiChunk(string data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out _))
                throw new HttpRequestException($"AI provider stream error: {ExtractErrorMessage(data)}");

            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                return (content.GetString(), false);
            }
        }
        catch (JsonException)
        {
            // Skip malformed JSON lines
        }

        return (null, false);
    }

    private List<string> ParseTalkPoints(string response)
    {
        // Simple parsing: split by lines and look for bullet points or numbered items
        var lines = response.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var talkPoints = new List<string>();

        foreach (var line in lines)
        {
            // Look for lines that start with bullets, numbers, or just contain substantial text
            if (line.StartsWith("-") || line.StartsWith("•") ||
                line.StartsWith("*") || char.IsDigit(line[0]))
            {
                var point = line.TrimStart('-', '•', '*', ' ', '1', '2', '3', '4', '5', '6', '7', '8', '9', '0', '.', ')');
                if (!string.IsNullOrWhiteSpace(point))
                {
                    talkPoints.Add(point.Trim());
                }
            }
        }

        // If no bullet points found, return the whole response as one point
        if (talkPoints.Count == 0 && !string.IsNullOrWhiteSpace(response))
        {
            talkPoints.Add(response);
        }

        return talkPoints;
    }

    // Request and response models
    private sealed record LlmMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record AnthropicRequest(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonPropertyName("system")] string? System,
        [property: JsonPropertyName("messages")] List<LlmMessage> Messages,
        [property: JsonPropertyName("stream")] bool? Stream);

    private class AnthropicResponse
    {
        [JsonPropertyName("content")]
        public List<AnthropicContent>? Content { get; set; }
    }

    private class AnthropicContent
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    private class OpenAiResponse
    {
        [JsonPropertyName("choices")]
        public List<OpenAiChoice>? Choices { get; set; }
    }

    private class OpenAiChoice
    {
        [JsonPropertyName("message")]
        public OpenAiMessage? Message { get; set; }
    }

    private class OpenAiMessage
    {
        [JsonPropertyName("content")]
        public string? Content { get; set; }
    }

    private class ModelListResponse
    {
        [JsonPropertyName("data")]
        public List<ModelEntry>? Data { get; set; }
    }

    private class ModelEntry
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }
    }
}
