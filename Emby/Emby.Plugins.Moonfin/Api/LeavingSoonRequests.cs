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

    /// <summary>Restarts a leaving title's countdown.</summary>
    [Route("/Moonfin/LeavingSoon/Keep/{ItemId}", "POST")]
    [Authenticated]
    public class KeepLeavingSoonItemRequest : IReturn<object>
    {
        public string ItemId { get; set; } = string.Empty;
    }

    /// <summary>Asks for a movie or series to be deleted. An admin has to approve it before anything happens.</summary>
    [Route("/Moonfin/LeavingSoon/RequestDelete/{ItemId}", "POST")]
    [Authenticated]
    public class RequestLeavingSoonDeletionRequest : IReturn<object>, IRequiresRequestStream
    {
        public string ItemId { get; set; } = string.Empty;
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    /// <summary>The deletion requests, for the admin's queue. Admins only.</summary>
    [Route("/Moonfin/LeavingSoon/Requests", "GET")]
    [Authenticated]
    public class GetLeavingSoonRequestsRequest : IReturn<object>
    {
        public string? Status { get; set; }
    }

    /// <summary>Schedules a request for deletion on a date. Admins only.</summary>
    [Route("/Moonfin/LeavingSoon/Requests/{Id}/Approve", "POST")]
    [Authenticated]
    public class ApproveLeavingSoonRequestRequest : IReturn<object>, IRequiresRequestStream
    {
        public string Id { get; set; } = string.Empty;
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    /// <summary>Turns a waiting request down, with an optional note. Admins only.</summary>
    [Route("/Moonfin/LeavingSoon/Requests/{Id}/Reject", "POST")]
    [Authenticated]
    public class RejectLeavingSoonRequestRequest : IReturn<object>, IRequiresRequestStream
    {
        public string Id { get; set; } = string.Empty;
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    /// <summary>Takes a scheduled request off its date. Admins only.</summary>
    [Route("/Moonfin/LeavingSoon/Requests/{Id}/Cancel", "POST")]
    [Authenticated]
    public class CancelLeavingSoonRequestRequest : IReturn<object>, IRequiresRequestStream
    {
        public string Id { get; set; } = string.Empty;
        public System.IO.Stream RequestStream { get; set; } = null!;
    }
}
