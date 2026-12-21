using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    [Route("/Moonfin/Themes", "GET")]
    [Authenticated]
    public class GetThemesRequest : IReturn<object>
    {
        /// <summary>2 for the stored files. Without it apps get version 1 copies.</summary>
        public int? SchemaVersion { get; set; }
    }

    [Route("/Moonfin/Themes/{ThemeId}", "GET")]
    [Authenticated]
    public class GetThemeByIdRequest : IReturn<object>
    {
        public string? ThemeId { get; set; }

        /// <summary>2 for the stored file. Without it apps get a version 1 copy.</summary>
        public int? SchemaVersion { get; set; }
    }

    [Route("/Moonfin/Admin/Themes", "GET")]
    [Authenticated(Roles = "Admin")]
    public class GetAdminThemesRequest : IReturn<object> { }

    [Route("/Moonfin/Admin/Themes/{ThemeId}", "GET")]
    [Authenticated(Roles = "Admin")]
    public class DownloadThemeRequest : IReturn<object>
    {
        public string? ThemeId { get; set; }
    }

    [Route("/Moonfin/Admin/Themes", "POST")]
    [Authenticated(Roles = "Admin")]
    public class UploadThemeRequest : IReturn<object>, IRequiresRequestStream
    {
        public System.IO.Stream RequestStream { get; set; } = null!;
    }

    [Route("/Moonfin/Admin/Themes/{ThemeId}", "DELETE")]
    [Authenticated(Roles = "Admin")]
    public class DeleteThemeRequest : IReturn<object>
    {
        public string? ThemeId { get; set; }
    }
}
