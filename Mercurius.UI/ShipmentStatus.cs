using MudBlazor;

namespace Mercurius.Client
{
    // How a shipment's status looks, in the list and on its own page.
    public static class ShipmentStatus
    {
        public const string Received = "Received";

        public static Color Color(string status) => status switch
        {
            Received => MudBlazor.Color.Success,
            "Delayed" => MudBlazor.Color.Warning,
            "Damaged" => MudBlazor.Color.Error,
            _ => MudBlazor.Color.Info
        };
    }
}
