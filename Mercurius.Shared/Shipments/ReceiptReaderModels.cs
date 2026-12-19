namespace Mercurius.Shared.Shipments
{
    /// <summary>
    /// The AI models that can read a delivery receipt photo (Settings → Receipt reader). A choice is
    /// stored as "claude:&lt;model id&gt;", "nvidia:&lt;model id&gt;" (any vision model on build.nvidia.com)
    /// or "google-vision".
    /// </summary>
    public static class ReceiptReaderModels
    {
        public const string ClaudePrefix = "claude:";
        public const string NvidiaPrefix = "nvidia:";
        public const string GoogleVision = "google-vision";
        public const string DefaultClaude = ClaudePrefix + "claude-haiku-5-5";
        public const string DefaultNvidia = NvidiaPrefix + "meta/llama-3.2-90b-vision-instruct";

        public static readonly IReadOnlyList<ReceiptReaderModelOption> Options = new List<ReceiptReaderModelOption>
        {
            new(DefaultClaude, "Claude Haiku 5.5", "Claude", "Cheapest Claude. About ₱0.30 a receipt."),
            new(ClaudePrefix + "claude-sonnet-5-5", "Claude Sonnet 5.5", "Claude", "More careful, about 20 times the cost of Haiku."),
            new(DefaultNvidia, "Llama 3.2 90B Vision", "NVIDIA", "Meta's large vision model."),
            new(NvidiaPrefix + "meta/llama-4-maverick-17b-128e-instruct", "Llama 4 Maverick", "NVIDIA", "Meta's newer multimodal model."),
            new(NvidiaPrefix + "nvidia/nemotron-nano-12b-v2-vl", "Nemotron Nano 12B VL", "NVIDIA", "NVIDIA's small document reader. Fast."),
            new(NvidiaPrefix + "mistralai/mistral-large-3-675b-instruct-2512", "Mistral Large 3", "NVIDIA", "Mistral's large multimodal model."),
            new(NvidiaPrefix + "moonshotai/kimi-k2.5", "Kimi K2.5", "NVIDIA", "Moonshot's multimodal model."),
            new(GoogleVision, "Google Cloud Vision", "Google", "Reads the text only; lines are matched by name. No batch or expiry."),
        };

        public static bool IsValid(string? choice) =>
            choice == GoogleVision
            || choice is not null && (choice.StartsWith(ClaudePrefix) || choice.StartsWith(NvidiaPrefix))
               && choice.Length > choice.IndexOf(':') + 1 && choice.Length <= 200 && !choice.Any(char.IsWhiteSpace);

        public static string Provider(string choice) =>
            choice.StartsWith(ClaudePrefix) ? "Claude" : choice.StartsWith(NvidiaPrefix) ? "NVIDIA" : "Google";

        public static string ModelId(string choice) => choice.Contains(':') ? choice[(choice.IndexOf(':') + 1)..] : choice;

        public static string DisplayName(string choice) =>
            Options.FirstOrDefault(o => o.Value == choice)?.Label ?? ModelId(choice);
    }

    public sealed record ReceiptReaderModelOption(string Value, string Label, string Provider, string Note);

    public class ReceiptReaderSettingsDto
    {
        /// <summary>The model this business reads receipts with (see <see cref="ReceiptReaderModels"/>).</summary>
        public string Model { get; set; } = ReceiptReaderModels.DefaultClaude;
        /// <summary>True when the model is the automatic default (nothing chosen yet).</summary>
        public bool IsDefault { get; set; }
        public bool HasAnthropicKey { get; set; }
        public bool AnthropicKeyFromServer { get; set; }
        public bool HasNvidiaKey { get; set; }
        public bool NvidiaKeyFromServer { get; set; }
        public bool GoogleVisionConfigured { get; set; }
    }

    public class SaveReceiptReaderModelRequest
    {
        public string Model { get; set; } = string.Empty;
    }

    public class SaveReceiptReaderKeyRequest
    {
        public string Key { get; set; } = string.Empty;
    }
}
