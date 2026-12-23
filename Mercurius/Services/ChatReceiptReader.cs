using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mercurius.Repo.Models;
using Mercurius.Shared.Shipments;

namespace Mercurius.Services
{
    /// <summary>
    /// Reads a delivery receipt photo with a vision model behind an OpenAI-style chat completions API: NVIDIA NIM
    /// (build.nvidia.com) or Google Gemini (its OpenAI-compatible endpoint, which has a free tier). Same instructions
    /// and answer as <see cref="ClaudeReceiptReader"/>, but the JSON shape is asked for in the prompt (NIM models can't
    /// be held to a schema) and the answer is parsed leniently. Config: Nvidia:BaseUrl (default
    /// https://integrate.api.nvidia.com/v1), Gemini:BaseUrl (default https://generativelanguage.googleapis.com/v1beta/openai);
    /// the key comes from <see cref="ReceiptReaderSettings"/>. The image is sent to that company and not stored by Mercurius.
    /// </summary>
    public sealed class ChatReceiptReader
    {
        public sealed record ChatProvider(string Name, string ConfigKey, string DefaultBaseUrl, string KeyHint, string ModelHint);

        public static readonly ChatProvider Nvidia = new("NVIDIA", "Nvidia:BaseUrl", "https://integrate.api.nvidia.com/v1",
            "NVIDIA refused the API key. Check it in Settings → Receipt reader.", "build.nvidia.com");
        public static readonly ChatProvider Gemini = new("Gemini", "Gemini:BaseUrl", "https://generativelanguage.googleapis.com/v1beta/openai",
            "Google refused the Gemini API key. Check it in Settings → Receipt reader.", "ai.google.dev/gemini-api/docs/models");

        private readonly HttpClient _http;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ChatReceiptReader> _logger;

        public ChatReceiptReader(HttpClient http, IConfiguration configuration, ILogger<ChatReceiptReader> logger)
        {
            _http = http;
            _configuration = configuration;
            _logger = logger;
        }

        private string BaseUrl(ChatProvider provider) =>
            (string.IsNullOrWhiteSpace(_configuration[provider.ConfigKey]) ? provider.DefaultBaseUrl : _configuration[provider.ConfigKey]!).TrimEnd('/');

        public async Task<ReceiptScanResponseDto> ReadAsync(byte[] image, IReadOnlyCollection<Product> products,
            string apiKey, string model, ChatProvider provider, TenantBusiness business, CancellationToken ct, string? examples = null)
        {
            var catalog = ReceiptPrompt.Catalog(products);
            var byId = catalog.ToDictionary(p => p.Id);

            var body = new
            {
                model,
                max_tokens = 8192,
                temperature = 0.0,
                stream = false,
                messages = new object[]
                {
                    new { role = "system", content = ReceiptPrompt.Instructions(business) + " " + ReceiptPrompt.JsonShape },
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = ReceiptPrompt.CatalogText(catalog, business) + ReceiptPrompt.ExamplesBlock(examples) },
                            new { type = "image_url", image_url = new { url = $"data:{ReceiptPrompt.MimeType(image)};base64,{Convert.ToBase64String(image)}" } },
                            new { type = "text", text = "Read this receipt and return its item lines as JSON." },
                        },
                    },
                },
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl(provider) + "/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _http.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("{Provider} {Model} answered {Status}: {Body}", provider.Name, model, (int)response.StatusCode, Shorten(json, 500));
                var detail = ErrorDetail(json);
                throw new ReceiptOcrException((int)response.StatusCode switch
                {
                    401 or 403 => provider.KeyHint,
                    // Gemini answers 400 "API key not valid" for a bad key.
                    400 when detail.Contains("API key", StringComparison.OrdinalIgnoreCase) => provider.KeyHint,
                    404 => $"{provider.Name} doesn't offer \"{model}\" to this API key. Check the name on {provider.ModelHint}, or pick another model.",
                    413 => $"The photo is too big for this {provider.Name} model. Try a smaller photo or another model.",
                    429 => $"{provider.Name}'s free limit was reached. Wait a minute (or until tomorrow) and try again.",
                    502 or 503 or 504 => $"{provider.Name}'s service for {model} is down or busy right now ({detail}). Try again later, or pick another model.",
                    _ => $"{provider.Name} couldn't read the receipt with {model}: {detail}",
                });
            }

            string text;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var message = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
                text = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                    ? content.GetString() ?? "" : "";
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
            {
                throw new ReceiptOcrException($"{provider.Name}'s answer wasn't in the expected format. Try again, or pick another model.");
            }

            return ReceiptPrompt.ToSuggestions(ReceiptPrompt.Parse(text), byId);
        }

        private static string ErrorDetail(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                // Gemini can wrap its error in a one-item array.
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
                if (root.ValueKind != JsonValueKind.Object) return Shorten(json, 200);
                if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String) return Shorten(detail.GetString()!, 200);
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String) return Shorten(error.GetString()!, 200);
                    if (error.TryGetProperty("message", out var m)) return Shorten(m.GetString() ?? "", 200);
                }
            }
            catch (JsonException) { }
            return Shorten(json, 200);
        }

        private static string Shorten(string value, int max) => value.Length <= max ? value : value[..max];
    }
}
