using System.Security.Cryptography;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.DataProtection;

namespace Mercurius.Services
{
    /// <summary>
    /// Which AI model reads this business's receipt photos, and the API keys for it. Stored per business in
    /// IntegrationSettings: row "ReceiptReader" (Model = the choice), rows "Anthropic", "Nvidia" and "Gemini" (the key,
    /// encrypted with the data-protection keys, never sent back to the browser). A business without its own
    /// key uses the server's (Anthropic:ApiKey, Nvidia:ApiKey, Gemini:ApiKey). With nothing chosen: Claude Haiku 5.5 if a
    /// Claude key exists, else Gemini Flash if a Gemini key does, else NVIDIA's default if an NVIDIA key does, else Google Cloud Vision.
    /// </summary>
    public sealed class ReceiptReaderSettings
    {
        public const string ReaderRow = "ReceiptReader";
        public const string AnthropicRow = "Anthropic";
        public const string NvidiaRow = "Nvidia";
        public const string GeminiRow = "Gemini";
        private const string KeyPurpose = "Mercurius.ReceiptReader.ApiKey";

        private readonly IUnitOfWork _unitOfWork;
        private readonly IDataProtectionProvider _protection;
        private readonly IConfiguration _configuration;
        private readonly GoogleVisionReceiptOcr _vision;

        public ReceiptReaderSettings(IUnitOfWork unitOfWork, IDataProtectionProvider protection, IConfiguration configuration, GoogleVisionReceiptOcr vision)
        {
            _unitOfWork = unitOfWork; _protection = protection; _configuration = configuration; _vision = vision;
        }

        public bool GoogleVisionConfigured => _vision.IsConfigured;
        private string? ServerKey(string row) => NullIfBlank(_configuration[row + ":ApiKey"]);

        public async Task<IntegrationSetting?> FindAsync(string row, CancellationToken ct) =>
            (await _unitOfWork.Repository<IntegrationSetting>().FindAsync(s => s.Provider == row, ct)).FirstOrDefault();

        /// <summary>The business's own key, else the server's.</summary>
        public async Task<string?> KeyAsync(string row, CancellationToken ct) =>
            Unprotect((await FindAsync(row, ct))?.ProtectedToken) ?? ServerKey(row);

        public async Task<string> ModelAsync(CancellationToken ct)
        {
            var saved = (await FindAsync(ReaderRow, ct))?.Model;
            if (ReceiptReaderModels.IsValid(saved)) return saved!;
            if (await KeyAsync(AnthropicRow, ct) != null) return ReceiptReaderModels.DefaultClaude;
            if (await KeyAsync(GeminiRow, ct) != null) return ReceiptReaderModels.DefaultGemini;
            if (await KeyAsync(NvidiaRow, ct) != null) return ReceiptReaderModels.DefaultNvidia;
            return ReceiptReaderModels.GoogleVision;
        }

        public async Task<ReceiptReaderSettingsDto> GetAsync(CancellationToken ct)
        {
            var anthropic = Unprotect((await FindAsync(AnthropicRow, ct))?.ProtectedToken);
            var nvidia = Unprotect((await FindAsync(NvidiaRow, ct))?.ProtectedToken);
            var gemini = Unprotect((await FindAsync(GeminiRow, ct))?.ProtectedToken);
            var saved = (await FindAsync(ReaderRow, ct))?.Model;
            return new ReceiptReaderSettingsDto
            {
                Model = await ModelAsync(ct),
                IsDefault = !ReceiptReaderModels.IsValid(saved),
                HasAnthropicKey = anthropic != null || ServerKey(AnthropicRow) != null,
                AnthropicKeyFromServer = anthropic == null && ServerKey(AnthropicRow) != null,
                HasNvidiaKey = nvidia != null || ServerKey(NvidiaRow) != null,
                NvidiaKeyFromServer = nvidia == null && ServerKey(NvidiaRow) != null,
                HasGeminiKey = gemini != null || ServerKey(GeminiRow) != null,
                GeminiKeyFromServer = gemini == null && ServerKey(GeminiRow) != null,
                GoogleVisionConfigured = _vision.IsConfigured,
            };
        }

        public Task SaveModelAsync(string model, CancellationToken ct) => SaveAsync(ReaderRow, s => s.Model = model, ct);

        public Task SaveKeyAsync(string row, string? key, CancellationToken ct) =>
            SaveAsync(row, s => s.ProtectedToken = key == null ? null : _protection.CreateProtector(KeyPurpose).Protect(key), ct);

        private async Task SaveAsync(string row, Action<IntegrationSetting> change, CancellationToken ct)
        {
            var setting = await FindAsync(row, ct);
            var isNew = setting == null;
            setting ??= new IntegrationSetting { Provider = row };
            change(setting);
            setting.UpdatedUtc = DateTime.UtcNow;
            if (isNew) await _unitOfWork.Repository<IntegrationSetting>().AddAsync(setting, ct);
            else await _unitOfWork.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        private string? Unprotect(string? protectedKey)
        {
            if (string.IsNullOrEmpty(protectedKey)) return null;
            try { return _protection.CreateProtector(KeyPurpose).Unprotect(protectedKey); }
            catch (CryptographicException) { return null; }
        }

        private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
