using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using MediaBrowser.Common;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Services;
using Moonfin.Avatars;

namespace Emby.Plugins.Moonfin.Api
{
    public class AvatarsService : IService, IRequiresRequest, IHasResultFactory
    {
        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        public AvatarsService(IApplicationHost appHost)
        {
            ResultFactory = appHost.Resolve<IHttpResultFactory>();
        }

        public object Get(GetAvatarsRequest request) =>
            ResultFactory.GetResult(Request, new MemoryStream(AvatarPack.Manifest, writable: false), "application/json; charset=utf-8", null);

        public Task<object?> Get(GetAvatarRequest request) => Result(AvatarPack.Full(request.Id), "image/webp");

        public Task<object?> Get(GetAvatarThumbRequest request) => Result(AvatarPack.Thumb(request.Id), "image/png");

        public Task<object?> Get(GetAvatarBase64Request request) => Result(AvatarPack.Base64(request.Id), "text/plain; charset=utf-8");

        private async Task<object?> Result(byte[]? bytes, string contentType)
        {
            if (bytes == null)
            {
                Request.Response.StatusCode = 404;
                return null;
            }

            // Emby adds its own no-store to a plain result and overwrites a Cache-Control passed
            // with a static one, so the header goes straight on the response and the static result
            // adds only "public" to it.
            Request.Response.AddHeader("Cache-Control", AvatarPack.CacheControl);
            using var md5 = MD5.Create();
            return await ResultFactory.GetStaticResult(Request, new StaticResultOptions
            {
                ContentType = contentType,
                ContentLength = bytes.Length,
                CacheKey = new Guid(md5.ComputeHash(bytes)),
                AllowPublicCache = true,
                ResponseHeaders = new Dictionary<string, string> { ["X-Content-Type-Options"] = "nosniff" },
                ContentFactory = (start, end, cancel) => Task.FromResult(new StreamHandler
                {
                    Stream = new MemoryStream(bytes, writable: false),
                    Length = bytes.Length,
                    TotalLength = bytes.Length,
                }),
            }).ConfigureAwait(false);
        }
    }
}
