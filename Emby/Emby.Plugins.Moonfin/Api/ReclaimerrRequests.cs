using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    [Route("/Moonfin/Reclaimerr/LeavingSoon", "GET")]
    [Authenticated]
    public class GetReclaimerrLeavingSoonRequest : IReturn<object>
    {
    }

    [Route("/Moonfin/Reclaimerr/Test", "POST")]
    [Authenticated(Roles = "Admin")]
    public class TestReclaimerrRequest : IReturn<object>
    {
        public string? Url { get; set; }

        public string? ApiToken { get; set; }
    }
}
