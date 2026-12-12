using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using RepairApi.Models;

namespace RepairApi.Services;

/// <summary>
/// Exception thrown when an upstream AI diagnosis call fails with a mapped HTTP status code.
/// </summary>
public class AiServiceException : Exception
{
    public int StatusCode { get; }

    public AiServiceException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

/// <summary>
/// Calls Google Gemini API for real AI-powered device diagnostics when GEMINI_API_KEY is configured.
/// </summary>
public class AiDiagnosisService
{
    private readonly HttpClient _httpClient;
    private readonly string? _apiKey;
    private readonly string _model;
    private static readonly ConcurrentDictionary<string, (AiDiagnosisResult Result, DateTimeOffset ExpiresAt)> _cache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private const int MaxCacheEntries = 64;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);
    public string ModelName => _model;

    public AiDiagnosisService(HttpClient httpClient)
    {
        _httpClient = httpClient;
        _apiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        var envModel = Environment.GetEnvironmentVariable("GEMINI_MODEL");
        _model = string.IsNullOrWhiteSpace(envModel) ? "gemini-3.5-flash-lite" : envModel.Trim();
    }

    public async Task<AiDiagnosisResult> DiagnoseAsync(AiDiagnoseRequestDto input, EstimateResult estimate)
    {
        if (!IsConfigured)
        {
            throw new AiServiceException(
                StatusCodes.Status503ServiceUnavailable,
                "AI diagnosis is not configured. Add GEMINI_API_KEY in backend/.env to enable real AI diagnostics."
            );
        }

        var cacheKey = BuildCacheKey(input);
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Result;
        }

        var endpoint =
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(_model)}:generateContent";

        var prompt = $$"""
            You are an expert sustainable electronics repair technician in India.
            Analyze the following device repair problem and return ONLY valid JSON with these exact keys:
            - "likelyCause": string (concise technical explanation, max 2 sentences)
            - "recommendedFix": string (specific repair steps/parts recommended, max 2 sentences)
            - "estimatedRepairCost": string (realistic estimated repair cost range in India in INR using ₹, e.g. "₹2,200 – ₹3,800", grounded in the local repair range)
            - "repairabilityScore": integer from 1 to 10 (10 = very easy/worth repairing)
            - "repairVsReplaceAdvice": string (clear advice comparing estimated repair cost vs replacement cost in INR, max 2 sentences)
            - "safetyTip": string (1 practical precaution before bringing the device for repair)

            Context:
            - Device Type: {{estimate.DeviceLabel}}
            - Device Model: {{input.DeviceModel}}
            - Issue Category: {{estimate.IssueLabel}}
            - Urgency Tier: {{estimate.Urgency}}
            - Estimated Local Repair Range (INR): ₹{{estimate.Min}} to ₹{{estimate.Max}}
            - Average Replacement Cost (INR): ₹{{estimate.ReplaceCost}}
            - User Problem Description: {{input.Description}}
            """;

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                responseMimeType = "application/json",
                temperature = 0.3
            }
        };

        var payloadJson = JsonSerializer.Serialize(payload);

        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Add("x-goog-api-key", _apiKey);
            request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request);
            }
            catch (TaskCanceledException)
            {
                throw new AiServiceException(
                    StatusCodes.Status504GatewayTimeout,
                    "Gemini AI request timed out. Please try again."
                );
            }
            catch (HttpRequestException)
            {
                if (attempt < maxAttempts)
                {
                    await Task.Delay(400 * attempt);
                    continue;
                }

                throw new AiServiceException(
                    StatusCodes.Status502BadGateway,
                    "Unable to reach Gemini AI service. Check network connectivity."
                );
            }

            using (response)
            {
                var bodyText = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    if (attempt < maxAttempts && IsTransientStatus(response.StatusCode))
                    {
                        await Task.Delay(400 * attempt);
                        continue;
                    }

                    throw CreateUpstreamHttpException(response.StatusCode);
                }

                var parsed = ParseGeminiDiagnosis(bodyText, estimate);
                CacheResult(cacheKey, parsed, now);
                return parsed;
            }
        }

        throw new AiServiceException(
            StatusCodes.Status502BadGateway,
            "Gemini AI diagnosis failed after retry."
        );
    }

    private string BuildCacheKey(AiDiagnoseRequestDto input) =>
        $"{_model}|{input.DeviceType.Trim()}|{input.DeviceModel.Trim().ToLowerInvariant()}|{input.IssueKey.Trim().ToLowerInvariant()}|{input.Urgency.Trim().ToLowerInvariant()}|{input.Description.Trim()}";

    private static void CacheResult(string key, AiDiagnosisResult result, DateTimeOffset now)
    {
        if (_cache.Count >= MaxCacheEntries)
        {
            foreach (var entry in _cache)
            {
                if (entry.Value.ExpiresAt <= now || _cache.Count >= MaxCacheEntries)
                {
                    _cache.TryRemove(entry.Key, out _);
                }
            }
        }
        _cache[key] = (result, now.Add(CacheTtl));
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private AiServiceException CreateUpstreamHttpException(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return statusCode switch
        {
            HttpStatusCode.BadRequest => new AiServiceException(
                StatusCodes.Status502BadGateway,
                "Gemini API rejected the diagnostic request. Verify GEMINI_MODEL and request parameters."
            ),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiServiceException(
                StatusCodes.Status502BadGateway,
                "Gemini API key is invalid or unauthorized. Verify GEMINI_API_KEY in backend/.env."
            ),
            HttpStatusCode.NotFound => new AiServiceException(
                StatusCodes.Status502BadGateway,
                $"Gemini model '{_model}' was not found or is unavailable. Update GEMINI_MODEL in backend/.env."
            ),
            HttpStatusCode.TooManyRequests => new AiServiceException(
                StatusCodes.Status429TooManyRequests,
                "Gemini API rate limit or quota exceeded. Please wait and try again."
            ),
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => new AiServiceException(
                StatusCodes.Status503ServiceUnavailable,
                $"Gemini AI service is temporarily unavailable (HTTP {code}). Please try again."
            ),
            _ => new AiServiceException(
                StatusCodes.Status502BadGateway,
                $"Gemini API request failed with HTTP {code}. Verify GEMINI_API_KEY and GEMINI_MODEL in backend/.env."
            )
        };
    }

    private AiDiagnosisResult ParseGeminiDiagnosis(string bodyText, EstimateResult estimate)
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyText);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                throw new AiServiceException(
                    StatusCodes.Status502BadGateway,
                    "Gemini AI did not return a diagnostic candidate. Please rephrase the description and try again."
                );
            }

            var firstCandidate = candidates[0];
            if (!firstCandidate.TryGetProperty("content", out var contentEl) ||
                !contentEl.TryGetProperty("parts", out var partsEl) ||
                partsEl.ValueKind != JsonValueKind.Array ||
                partsEl.GetArrayLength() == 0 ||
                !partsEl[0].TryGetProperty("text", out var textEl))
            {
                throw new AiServiceException(
                    StatusCodes.Status502BadGateway,
                    "Gemini AI returned an incomplete diagnosis response."
                );
            }

            var candidateText = textEl.GetString();
            if (string.IsNullOrWhiteSpace(candidateText))
            {
                throw new AiServiceException(
                    StatusCodes.Status502BadGateway,
                    "Gemini AI returned an empty diagnosis."
                );
            }

            // Clean accidental markdown code fences if present
            var cleanedJson = candidateText.Trim();
            if (cleanedJson.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewline = cleanedJson.IndexOf('\n');
                if (firstNewline >= 0)
                {
                    cleanedJson = cleanedJson[(firstNewline + 1)..];
                }
                if (cleanedJson.EndsWith("```", StringComparison.Ordinal))
                {
                    cleanedJson = cleanedJson[..^3];
                }
                cleanedJson = cleanedJson.Trim();
            }

            using var parsedJson = JsonDocument.Parse(cleanedJson);
            var root = parsedJson.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new AiServiceException(
                    StatusCodes.Status502BadGateway,
                    "Gemini AI returned an unexpected diagnosis format."
                );
            }

            var score = 8;
            foreach (var prop in root.EnumerateObject())
            {
                if (string.Equals(prop.Name, "repairabilityScore", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.TryGetInt32(out var s))
                {
                    score = Math.Clamp(s, 1, 10);
                    break;
                }
            }

            var estimatedCost = GetStringProp(root, "estimatedRepairCost");
            if (string.IsNullOrWhiteSpace(estimatedCost))
            {
                var inr = new CultureInfo("en-IN");
                estimatedCost = $"{estimate.Min.ToString("C0", inr)} – {estimate.Max.ToString("C0", inr)}";
            }

            return new AiDiagnosisResult(
                Provider: "Google Gemini",
                Model: _model,
                LikelyCause: GetStringProp(root, "likelyCause"),
                RecommendedFix: GetStringProp(root, "recommendedFix"),
                EstimatedRepairCost: estimatedCost,
                RepairabilityScore: score,
                RepairVsReplaceAdvice: GetStringProp(root, "repairVsReplaceAdvice"),
                SafetyTip: GetStringProp(root, "safetyTip")
            );
        }
        catch (AiServiceException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new AiServiceException(
                StatusCodes.Status502BadGateway,
                "Gemini AI returned an invalid JSON diagnosis response. Please try again."
            );
        }
    }

    private static string GetStringProp(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString() ?? string.Empty;
            }
        }
        return string.Empty;
    }
}
