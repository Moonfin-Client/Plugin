using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    [Route("/Moonfin/Notifications/KidsAsk", "POST")]
    [Authenticated]
    public class OpenKidsAskRequest : IReturn<object>, IRequiresRequestStream
    {
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    [Route("/Moonfin/Notifications/KidsAsk/{Id}", "GET")]
    [Authenticated]
    public class GetKidsAskRequest : IReturn<object>
    {
        public string? Id { get; set; }
    }

    [Route("/Moonfin/Notifications/KidsAsk/{Id}", "POST")]
    [Authenticated]
    public class AnswerKidsAskRequest : IReturn<object>, IRequiresRequestStream
    {
        public string? Id { get; set; }
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    /// <summary>The profile the child's app syncs, so its grown-ups resolve the way its settings do.</summary>
    public class KidsAskBody
    {
        public string? Profile { get; set; }
    }

    public class KidsAskAnswerBody
    {
        public bool Approve { get; set; }
    }
}
