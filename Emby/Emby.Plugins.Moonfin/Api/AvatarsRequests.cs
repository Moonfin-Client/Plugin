using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    [Route("/Moonfin/Avatars", "GET")]
    [Authenticated]
    public class GetAvatarsRequest : IReturn<object> { }

    // The pictures are anonymous because TV image nodes can't send auth headers.

    [Route("/Moonfin/Avatars/{Id}", "GET")]
    [Unauthenticated]
    public class GetAvatarRequest : IReturn<object>
    {
        public string? Id { get; set; }
    }

    [Route("/Moonfin/Avatars/{Id}/Thumb", "GET")]
    [Unauthenticated]
    public class GetAvatarThumbRequest : IReturn<object>
    {
        public string? Id { get; set; }
    }

    [Route("/Moonfin/Avatars/{Id}/Base64", "GET")]
    [Unauthenticated]
    public class GetAvatarBase64Request : IReturn<object>
    {
        public string? Id { get; set; }
    }
}
