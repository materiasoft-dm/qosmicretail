using Mercurius.Services;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Settings → Receipt reader: which AI model reads delivery receipt photos, and this business's own
    /// Claude / NVIDIA / Gemini API keys (stored encrypted, never sent back). Online only, under /api/admin so the
    /// offline worker never saves it.
    /// </summary>
    [ApiController]
    [Route("api/admin/receipt-reader")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_RECEIPT_READER)]
    public class ReceiptReaderApiController : ControllerBase
    {
        private readonly ReceiptReaderSettings _settings;

        public ReceiptReaderApiController(ReceiptReaderSettings settings) => _settings = settings;

        [HttpGet]
        public async Task<ActionResult<ReceiptReaderSettingsDto>> Get(CancellationToken ct) => Ok(await _settings.GetAsync(ct));

        [HttpPut("model")]
        public async Task<IActionResult> SaveModel([FromBody] SaveReceiptReaderModelRequest request, CancellationToken ct)
        {
            var model = (request.Model ?? "").Trim();
            if (!ReceiptReaderModels.IsValid(model)) return BadRequest(new { error = "Choose a model, or type an NVIDIA model name like nvidia/nemotron-3.5-super-vl-120b-a12b." });
            await _settings.SaveModelAsync(model, ct);
            return NoContent();
        }

        [HttpPut("key/{provider}")]
        public async Task<IActionResult> SaveKey(string provider, [FromBody] SaveReceiptReaderKeyRequest request, CancellationToken ct)
        {
            var row = Row(provider);
            if (row == null) return NotFound();
            var key = (request.Key ?? "").Trim();
            if (key.Length < 16 || key.Length > 400 || key.Any(char.IsWhiteSpace))
                return BadRequest(new { error = "Paste the API key exactly as it was shown." });
            await _settings.SaveKeyAsync(row, key, ct);
            return NoContent();
        }

        [HttpDelete("key/{provider}")]
        public async Task<IActionResult> RemoveKey(string provider, CancellationToken ct)
        {
            var row = Row(provider);
            if (row == null) return NotFound();
            await _settings.SaveKeyAsync(row, null, ct);
            return NoContent();
        }

        private static string? Row(string provider) => provider.ToLowerInvariant() switch
        {
            "anthropic" => ReceiptReaderSettings.AnthropicRow,
            "nvidia" => ReceiptReaderSettings.NvidiaRow,
            "gemini" => ReceiptReaderSettings.GeminiRow,
            _ => null,
        };
    }
}
