using System.Net;
using System.Net.Http.Json;
using Mercurius.Shared.Common;
using Mercurius.Shared.Shipments;

namespace Mercurius.Client.Services
{
    /// <summary>Shipments → Stock added in Loyverse.</summary>
    public class AddedStockApiClient
    {
        private readonly HttpClient _http;
        public AddedStockApiClient(HttpClient http) => _http = http;

        private static int Offset => (int)DateTimeOffset.Now.Offset.TotalMinutes;

        /// <summary>Null when it couldn't be loaded, which is no reason for the Shipments page not to open.</summary>
        public async Task<AddedStockSummaryDto?> GetSummaryAsync()
        {
            try
            {
                return await _http.GetFromJsonAsync<AddedStockSummaryDto>("api/added-stock/summary");
            }
            catch (HttpRequestException)
            {
                return null;
            }
        }

        public async Task<List<AddedStockDto>> GetAsync(bool notDeliveries) =>
            (await _http.GetFromJsonAsync<ListResultDto<AddedStockDto>>($"api/added-stock?notDeliveries={(notDeliveries ? "true" : "false")}&utcOffsetMinutes={Offset}"))?.Items ?? new();

        /// <summary>OutOfDate: somebody else already dealt with some of the items, so the list has to be loaded again.</summary>
        public async Task<(RecordedDeliveryDto? Order, string? Error, bool OutOfDate)> RecordAsync(RecordDeliveryRequest request)
        {
            request.UtcOffsetMinutes = Offset;
            var response = await _http.PostAsJsonAsync("api/added-stock/delivery", request);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<RecordedDeliveryDto>(), null, false)
                : (null, await ErrorOf(response), response.StatusCode == HttpStatusCode.Conflict);
        }

        // Null when it worked, else what to show.
        public async Task<string?> UndoAsync(int purchaseOrderId) => await ErrorOf(await _http.PostAsync($"api/added-stock/delivery/{purchaseOrderId}/undo", null));

        public async Task<string?> SetAsideAsync(IEnumerable<int> ids, bool notADelivery) =>
            await ErrorOf(await _http.PostAsJsonAsync("api/added-stock/set-aside", new SetAsideAddedStockRequest { Ids = ids.ToList(), NotADelivery = notADelivery }));

        private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
            response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "It couldn't be saved.");
    }
}
