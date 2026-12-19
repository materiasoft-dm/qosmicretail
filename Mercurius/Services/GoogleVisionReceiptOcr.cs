using System.Net.Http.Json;
using System.Text.Json;

namespace Mercurius.Services
{
    /// <summary>
    /// Sends a single receipt image to Google Cloud Vision's document text detection API.
    /// The API key is read only on the server from GoogleCloudVision:ApiKey.
    /// </summary>
    public sealed class GoogleVisionReceiptOcr
    {
        private readonly HttpClient _http;
        private readonly string? _apiKey;

        public GoogleVisionReceiptOcr(HttpClient http, IConfiguration configuration)
        {
            _http = http;
            _apiKey = configuration["GoogleCloudVision:ApiKey"];
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);

        public async Task<string> ReadTextAsync(byte[] image, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
                throw new ReceiptOcrNotConfiguredException();

            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/images:annotate");
            request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", _apiKey);
            request.Content = JsonContent.Create(new
            {
                requests = new[]
                {
                    new
                    {
                        image = new { content = Convert.ToBase64String(image) },
                        features = new[] { new { type = "DOCUMENT_TEXT_DETECTION", maxResults = 1 } }
                    }
                }
            });

            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new ReceiptOcrException("Google Cloud Vision couldn't read this image. Try a clearer photo.");

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            string? text;
            try
            {
                using var result = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                var responses = result.RootElement.TryGetProperty("responses", out var r) ? r : default;
                if (responses.ValueKind != JsonValueKind.Array || responses.GetArrayLength() == 0)
                    throw new ReceiptOcrException("Google Cloud Vision returned no receipt text. Try a clearer photo.");

                var first = responses[0];
                if (first.TryGetProperty("error", out _))
                    throw new ReceiptOcrException("Google Cloud Vision couldn't read this image. Try a clearer photo.");

                text = first.TryGetProperty("fullTextAnnotation", out var annotation)
                    && annotation.TryGetProperty("text", out var detectedText)
                    ? detectedText.GetString()?.Trim()
                    : null;
            }
            catch (JsonException)
            {
                throw new ReceiptOcrException("Google Cloud Vision returned an unreadable response. Try again.");
            }

            if (string.IsNullOrWhiteSpace(text))
                throw new ReceiptOcrException("Google Cloud Vision couldn't read this image. Try a clearer photo.");

            return text;
        }
    }

    public sealed class ReceiptOcrNotConfiguredException : Exception { }

    public sealed class ReceiptOcrException(string message) : Exception(message) { }
}
