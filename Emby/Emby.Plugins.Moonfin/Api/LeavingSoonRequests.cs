using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    /// <summary>The Leaving Soon Home row for the calling user.</summary>
    [Route("/Moonfin/LeavingSoon/Row", "GET")]
    [Authenticated]
    public class GetLeavingSoonRowRequest : IReturn<object> { }

    /// <summary>Whether one item is leaving, for its details page.</summary>
    [Route("/Moonfin/LeavingSoon/Item/{ItemId}", "GET")]
    [Authenticated]
    public class GetLeavingSoonItemRequest : IReturn<object>
    {
        public string ItemId { get; set; } = string.Empty;
    }

    /// <summary>Keeps a leaving item for the number of days the admin set.</summary>
    [Route("/Moonfin/LeavingSoon/Keep/{ItemId}", "POST")]
    [Authenticated]
    public class KeepLeavingSoonItemRequest : IReturn<object>
    {
        public string ItemId { get; set; } = string.Empty;
    }
}
