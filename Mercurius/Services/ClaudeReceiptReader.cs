using Mercurius.Shared.Configuration;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;
using Anthropic.Models.Messages;
using Mercurius.Repo.Models;
using Mercurius.Shared.Shipments;

namespace Mercurius.Services
{
    /// <summary>
    /// Reads a delivery receipt photo with Claude and matches its lines to the given products in one
    /// step (the model sees the photo and the product list). Only suggestions come back: staff review
    /// them on the receiving form, and POST api/shipments stays the only path that changes stock.
    /// The key and model come from <see cref="ReceiptReaderSettings"/> (the business's own key, else
    /// Anthropic:ApiKey); Anthropic:BaseUrl is for tests. The image is sent to Anthropic and not stored.
    /// </summary>
    public sealed class ClaudeReceiptReader
    {
        // Claude refuses images over 5 MB; bigger photos go to Google Vision when it's configured.
        public const int MaxImageBytes = 5 * 1024 * 1024;
        private readonly string? _baseUrl;
        private readonly ILogger<ClaudeReceiptReader> _logger;

        public ClaudeReceiptReader(IConfiguration configuration, ILogger<ClaudeReceiptReader> logger)
        {
            _baseUrl = configuration["Anthropic:BaseUrl"];
            _logger = logger;
        }

        public async Task<ReceiptScanResponseDto> ReadAsync(byte[] image, IReadOnlyCollection<Product> products,
            string apiKey, string model, TenantBusiness business, CancellationToken ct, string? examples = null)
        {
            var catalog = ReceiptPrompt.Catalog(products);
            var byId = catalog.ToDictionary(p => p.Id);

            var client = string.IsNullOrWhiteSpace(_baseUrl)
                ? new AnthropicClient { ApiKey = apiKey }
                : new AnthropicClient { ApiKey = apiKey, BaseUrl = _baseUrl };

            var response = await client.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = 16000,
                System = ReceiptPrompt.Instructions(business),
                OutputConfig = new OutputConfig { Effort = Effort.Low, Format = new JsonOutputFormat { Schema = Schema } },
                Messages =
                [
                    new UserMessageParam
                    {
                        Content = new List<ContentBlockParam>
                        {
                            new TextBlockParam { Text = ReceiptPrompt.CatalogText(catalog, business) + ReceiptPrompt.ExamplesBlock(examples) },
                            new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(image), MediaType = MediaTypeOf(image) } },
                            new TextBlockParam { Text = "Read this receipt and return its item lines." },
                        },
                    },
                ],
            }, ct);

            if (response.StopReason != "end_turn")
            {
                _logger.LogWarning("Claude receipt read stopped with {StopReason}", response.StopReason?.ToString());
                throw new ReceiptOcrException("The receipt couldn't be read. Try a clearer photo.");
            }

            var text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
            return ReceiptPrompt.ToSuggestions(ReceiptPrompt.Parse(text), byId);
        }

        private static MediaType MediaTypeOf(byte[] image) => ReceiptPrompt.MimeType(image) switch
        {
            "image/png" => MediaType.ImagePng,
            "image/webp" => MediaType.ImageWebP,
            _ => MediaType.ImageJpeg,
        };

        private static readonly Dictionary<string, JsonElement> Schema = ReceiptPrompt.Schema();
    }

    /// <summary>What every AI receipt reader shares: the instructions, the product list, the answer's
    /// shape and how its lines become suggestions for the receiving form.</summary>
    internal static class ReceiptPrompt
    {
        // Keeps the prompt (and the cost) bounded for very large catalogs.
        private const int MaxProducts = 4000;

        public static List<Product> Catalog(IReadOnlyCollection<Product> products) => products.Take(MaxProducts).ToList();

        public static List<ClaudeReceiptLine> Parse(string text)
        {
            // Models without enforced JSON may wrap it in ```json fences or think aloud first.
            var cleaned = System.Text.RegularExpressions.Regex.Replace(text ?? "", "<think>[\\s\\S]*?</think>", "");
            var start = cleaned.IndexOf('{');
            var end = cleaned.LastIndexOf('}');
            if (start < 0 || end <= start) throw new ReceiptOcrException("The receipt couldn't be read. Try again or a clearer photo.");
            try
            {
                return JsonSerializer.Deserialize<ClaudeReceipt>(cleaned[start..(end + 1)], JsonOptions)?.Lines ?? new();
            }
            catch (JsonException)
            {
                throw new ReceiptOcrException("The model's answer wasn't in the expected format. Try again, or pick another model.");
            }
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        // Turns the model's lines into the same suggestions the form already understands. Anything that
        // doesn't name a product from the list, or has no quantity, is shown as a line to match by hand.
        internal static ReceiptScanResponseDto ToSuggestions(List<ClaudeReceiptLine> lines, IReadOnlyDictionary<int, Product> products)
        {
            var result = new ReceiptScanResponseDto();
            foreach (var line in lines)
            {
                var receiptText = Shorten(line.ReceiptText ?? string.Empty);
                if (line.ProductId is int id && products.TryGetValue(id, out var product)
                    && line.Quantity is decimal quantity && quantity > 0 && quantity <= 1_000_000m)
                {
                    result.Suggestions.Add(new ReceiptScanItemDto
                    {
                        ReceiptText = receiptText,
                        ProductId = product.Id,
                        ProductName = product.Name ?? string.Empty,
                        ProductCode = product.ProductCode ?? string.Empty,
                        Quantity = quantity,
                        UnitCost = line.UnitCost is decimal cost && cost >= 0 ? cost : product.CurrentCostPrice ?? 0m,
                        UnitSalePrice = product.CurrentSalePrice ?? 0m,
                        BatchNumber = string.IsNullOrWhiteSpace(line.BatchNumber) ? null : line.BatchNumber.Trim(),
                        ExpiryDate = DateTime.TryParse(line.ExpiryDate, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var expiry) ? expiry.Date : null,
                        MatchConfidence = 0.9m
                    });
                }
                else if (receiptText.Length > 0 && result.Unmatched.Count < 30)
                {
                    result.Unmatched.Add(new ReceiptScanItemDto
                    {
                        ReceiptText = receiptText,
                        Quantity = line.Quantity is decimal q && q > 0 && q <= 1_000_000m ? q : null,
                        UnitCost = line.UnitCost is decimal cost && cost >= 0 ? cost : 0m,
                        BatchNumber = string.IsNullOrWhiteSpace(line.BatchNumber) ? null : line.BatchNumber.Trim(),
                        ExpiryDate = DateTime.TryParse(line.ExpiryDate, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var expiry) ? expiry.Date : null,
                    });
                }
            }
            result.UnmatchedLines = result.Unmatched.Select(l => l.ReceiptText).ToList();
            return result;
        }

        private static string Shop(TenantBusiness business) => business.Type.Key switch
        {
            BusinessTypes.Retail => "retail store",
            BusinessTypes.Food => "restaurant",
            _ => "pharmacy",
        };

        // Only a pharmacy's items have strengths, dosage forms and drug abbreviations.
        public static string Instructions(TenantBusiness business)
        {
            var shop = Shop(business);
            var pharmacy = business.Type.Key == BusinessTypes.Pharmacy;
            return
                $"You read photos of supplier delivery receipts, invoices and delivery notes for a {shop} in the Philippines. " +
                "Return one entry per item line on the receipt, in the order printed. Ignore totals, taxes, discounts, payment and header lines. " +
                $"For each line give the item's description as printed in receipt_text (name, {(pharmacy ? "strength, form and pack" : "brand, model, size and pack")} as written, without the quantity, prices, batch or expiry), " +
                $"the quantity delivered (in the {shop}'s selling units when the receipt says so, e.g. {(pharmacy ? "2 boxes of 100 tablets = 200 if the product is sold per tablet" : "2 cases of 24 = 48 if the product is sold per piece")}; otherwise the number printed), " +
                "the unit cost per that unit if printed, " +
                (business.TracksExpiry
                    ? "and the batch/lot number and expiry date if printed (expiry as YYYY-MM-DD; use the last day of the month when only month and year are given). "
                    : "and null for the batch number and expiry date, which aren't used here. ") +
                $"Match each line to a product from the list by its id only when you are confident it is the same item, including {(pharmacy ? "strength and pack size" : "model, size, color and pack size")}; otherwise set product_id to null. " +
                $"Suppliers often word items differently from the {shop}'s list: " +
                (pharmacy
                    ? "abbreviations (HCl = hydrochloride, Na = sodium, tab = tablet, cap = capsule, susp = suspension, syr = syrup, inj = injection, amp = ampule), brand vs generic names, and different word order all count as the same item when strength and form agree. "
                    : "abbreviations (pc = piece, btl = bottle, blk = black, sm = small), shortened brand names and different word order all count as the same item when model, size and color agree. ") +
                "Never invent lines or numbers that aren't on the receipt. Use null for anything you can't read.";
        }

        /// <summary>Spelled out for models that can't be held to a JSON schema.</summary>
        public const string JsonShape =
            "Answer with JSON only, no other text, in exactly this shape: " +
            "{\"lines\":[{\"receipt_text\":\"...\",\"product_id\":123 or null,\"quantity\":10 or null,\"unit_cost\":12.5 or null,\"batch_number\":\"...\" or null,\"expiry_date\":\"YYYY-MM-DD\" or null}]}";

        /// <summary>Saved wordings for this supplier (<see cref="ReceiptNameMemory.ExamplesText"/>), after the product list.</summary>
        public static string ExamplesBlock(string? examples) => string.IsNullOrWhiteSpace(examples) ? "" : "\n" + examples;

        public static string CatalogText(List<Product> catalog, TenantBusiness business)
        {
            var sb = new StringBuilder($"Products in this {Shop(business)} (id | name | code | barcode):\n");
            foreach (var p in catalog)
                sb.Append(p.Id).Append(" | ").Append(p.Name).Append(" | ").Append(p.ProductCode).Append(" | ").Append(p.Barcode).Append('\n');
            return sb.ToString();
        }

        public static Dictionary<string, JsonElement> Schema() => new()
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(new
            {
                lines = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            receipt_text = new { type = "string" },
                            product_id = new { type = new[] { "integer", "null" } },
                            quantity = new { type = new[] { "number", "null" } },
                            unit_cost = new { type = new[] { "number", "null" } },
                            batch_number = new { type = new[] { "string", "null" } },
                            expiry_date = new { type = new[] { "string", "null" } },
                        },
                        required = new[] { "receipt_text", "product_id", "quantity", "unit_cost", "batch_number", "expiry_date" },
                        additionalProperties = false,
                    },
                },
            }),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "lines" }),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
        };

        public static string MimeType(byte[] image) =>
            image.Length > 3 && image[0] == 0x89 && image[1] == 0x50 ? "image/png"
            : image.Length > 11 && image[8] == 0x57 && image[9] == 0x45 ? "image/webp"
            : "image/jpeg";

        private static string Shorten(string value) => value.Length <= 180 ? value : value[..180];
    }

    internal sealed class ClaudeReceipt
    {
        [JsonPropertyName("lines")] public List<ClaudeReceiptLine> Lines { get; set; } = new();
    }

    internal sealed class ClaudeReceiptLine
    {
        [JsonPropertyName("receipt_text")] public string? ReceiptText { get; set; }
        [JsonPropertyName("product_id")] public int? ProductId { get; set; }
        [JsonPropertyName("quantity")] public decimal? Quantity { get; set; }
        [JsonPropertyName("unit_cost")] public decimal? UnitCost { get; set; }
        [JsonPropertyName("batch_number")] public string? BatchNumber { get; set; }
        [JsonPropertyName("expiry_date")] public string? ExpiryDate { get; set; }
    }
}
