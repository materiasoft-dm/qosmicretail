using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mercurius.Repo.Models;
using Mercurius.Shared.Shipments;

namespace Mercurius.Services
{
    /// <summary>
    /// Reads a delivery receipt photo with a vision model hosted on NVIDIA NIM (build.nvidia.com), through
    /// its OpenAI-style chat completions API. Same instructions and answer as <see cref="ClaudeReceiptReader"/>,
    /// but NIM models can't be held to a JSON schema, so the shape is asked for in the prompt and the answer
    /// is parsed leniently. Config: Nvidia:BaseUrl (default https://integrate.api.nvidia.com/v1); the key comes
    /// from <see cref="ReceiptReaderSettings"/>. The image is sent to NVIDIA and not stored by Mercurius.
    /// </summary>
    public sealed class NvidiaReceiptReader
    {
        public const string DefaultBaseUrl = "https://integrate.api.nvidia.com/v1";
        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly ILogger<NvidiaReceiptReader> _logger;

        public NvidiaReceiptReader(HttpClient http, IConfiguration configuration, ILogger<NvidiaReceiptReader> logger)
        {
            _http = http;
            _baseUrl = (string.IsNullOrWhiteSpace(configuration["Nvidia:BaseUrl"]) ? DefaultBaseUrl : configuration["Nvidia:BaseUrl"]!).TrimEnd('/');
            _logger = logger;
        }

        public async Task<ReceiptScanResponseDto> ReadAsync(byte[] image, IReadOnlyCollection<Product> products,
            string apiKey, string model, CancellationToken ct)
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
                    new { role = "system", content = ReceiptPrompt.Instructions + " " + ReceiptPrompt.JsonShape },
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = ReceiptPrompt.CatalogText(catalog) },
                            new { type = "image_url", image_url = new { url = $"data:{ReceiptPrompt.MimeType(image)};base64,{Convert.ToBase64String(image)}" } },
                            new { type = "text", text = "Read this receipt and return its item lines as JSON." },
                        },
                    },
                },
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _http.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("NVIDIA NIM {Model} answered {Status}: {Body}", model, (int)response.StatusCode, Shorten(json, 500));
                throw new ReceiptOcrException((int)response.StatusCode switch
                {
                    401 or 403 => "NVIDIA refused the API key. Check it in Settings → Receipt reader.",
                    404 => $"NVIDIA doesn't offer \"{model}\" to this API key. Check the name on build.nvidia.com, or pick another model.",
                    413 => "The photo is too big for this NVIDIA model. Try a smaller photo or another model.",
                    429 => "NVIDIA's free limit was reached. Wait a minute and try again.",
                    502 or 503 or 504 => $"NVIDIA's service for {model} is down or busy right now ({ErrorDetail(json)}). Try again later, or pick another model.",
                    _ => $"NVIDIA couldn't read the receipt with {model}: {ErrorDetail(json)}",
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
                throw new ReceiptOcrException("NVIDIA's answer wasn't in the expected format. Try again, or pick another model.");
            }

            return ReceiptPrompt.ToSuggestions(ReceiptPrompt.Parse(text), byId);
        }

        private static string ErrorDetail(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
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
