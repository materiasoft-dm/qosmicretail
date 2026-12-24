namespace Mercurius.Shared.Notifications
{
    /// <summary>What the bell in the top bar lists. Worked out from the records each time it is asked for; nothing is stored.</summary>
    public class NotificationsDto
    {
        public List<NotificationDto> Items { get; set; } = new();
        /// <summary>When the last Loyverse sync finished, so a dashboard that is open knows there are new figures. Only for whoever may open the dashboard.</summary>
        public DateTime? LoyverseSyncedUtc { get; set; }
    }

    public class NotificationDto
    {
        public string Icon { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        /// <summary>The page to handle it on.</summary>
        public string Link { get; set; } = string.Empty;
        /// <summary>What it adds to the number on the bell. 0: only listed.</summary>
        public int Count { get; set; }
        public DateTime? AtUtc { get; set; }
        /// <summary>An answer to something this person asked for: it counts until they open the bell. Anything else counts until it is dealt with.</summary>
        public bool IsAnswer { get; set; }
    }

    /// <summary>A phone or browser that shows notifications, as the browser describes it (PushSubscription).</summary>
    public class NotificationDeviceRequest
    {
        public string Endpoint { get; set; } = string.Empty;
        public string PublicKey { get; set; } = string.Empty;
        public string Secret { get; set; } = string.Empty;
    }

    public class NotificationKeyDto
    {
        public string PublicKey { get; set; } = string.Empty;
    }
}
