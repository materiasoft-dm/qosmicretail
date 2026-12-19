namespace Mercurius.Shared.Shipments
{
    /// <summary>
    /// The AI models that can read a delivery receipt photo (Settings → Receipt reader). A choice is
    /// stored as "claude:&lt;model id&gt;", "nvidia:&lt;model id&gt;" (any vision model on build.nvidia.com),
    /// "gemini:&lt;model id&gt;" (Google Gemini API, free tier available) or "google-vision".
    /// </summary>
    public static class ReceiptReaderModels
    {
        public const string ClaudePrefix = "claude:";
        public const string NvidiaPrefix = "nvidia:";
        public const string GeminiPrefix = "gemini:";
        public const string GoogleVision = "google-vision";
        public const string DefaultClaude = ClaudePrefix + "claude-haiku-5-5";
        public const string DefaultGemini = GeminiPrefix + "gemini-3.8-flash";
        public const string DefaultNvidia = NvidiaPrefix + "nvidia/nemotron-3.5-super-vl-120b-a12b";

        public static readonly IReadOnlyList<ReceiptReaderModelOption> Options = new List<ReceiptReaderModelOption>
        {
            new(DefaultClaude, "Claude Haiku 5.5", "Claude", "Cheapest Claude. About ₱0.30 a receipt."),
            new(ClaudePrefix + "claude-sonnet-5-5", "Claude Sonnet 5.5", "Claude", "More careful, about 20 times the cost of Haiku."),
            new(DefaultGemini, "Gemini 3.8 Flash", "Google Gemini", "Free with a Google AI Studio key (about 20 photos a day)."),
            // Checked against NVIDIA's model list (integrate.api.nvidia.com/v1/models) on 2026-12-19.
            new(DefaultNvidia, "Nemotron 3.5 Super VL", "NVIDIA", "NVIDIA's large vision-language model. Best NVIDIA pick for documents."),
            new(NvidiaPrefix + "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning", "Nemotron 3 Nano Omni", "NVIDIA", "Smaller and faster; thinks before answering."),
            new(NvidiaPrefix + "moonshotai/kimi-k3.1-pro", "Kimi K3.1 Pro", "NVIDIA", "Moonshot's large model."),
            new(GoogleVision, "Google Cloud Vision", "Google", "Reads the text only; lines are matched by name. No batch or expiry."),
        };

        public static bool IsValid(string? choice) =>
            choice == GoogleVision
            || choice is not null && (choice.StartsWith(ClaudePrefix) || choice.StartsWith(NvidiaPrefix) || choice.StartsWith(GeminiPrefix))
               && choice.Length > choice.IndexOf(':') + 1 && choice.Length <= 200 && !choice.Any(char.IsWhiteSpace);

        public static string Provider(string choice) =>
            choice.StartsWith(ClaudePrefix) ? "Claude" : choice.StartsWith(NvidiaPrefix) ? "NVIDIA"
            : choice.StartsWith(GeminiPrefix) ? "Gemini" : "Google";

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
        public bool HasGeminiKey { get; set; }
        public bool GeminiKeyFromServer { get; set; }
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
