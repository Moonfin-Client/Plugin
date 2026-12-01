using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Services;

namespace Emby.Plugins.Moonfin.Api
{
    /// <summary>
    /// Sends a file compressed as it goes out, so neither the file nor the compressed copy is held
    /// in memory.
    /// </summary>
    internal sealed class CompressedFileResult : IAsyncStreamWriter
    {
        private readonly string _path;
        private readonly string _contentType;
        private readonly string _encoding;
        private readonly string _etag;

        public CompressedFileResult(string path, string contentType, string encoding, string etag)
        {
            _path = path;
            _contentType = contentType;
            _encoding = encoding;
            _etag = etag;
        }

        /// <summary>
        /// The encoding to send, or null when the client accepts neither. Browsers only ask for
        /// Brotli over https, so gzip covers plain http.
        /// </summary>
        public static string? PickEncoding(string? acceptEncoding)
        {
            var accepted = (acceptEncoding ?? string.Empty).Split(',')
                .Select(value => StringWithQualityHeaderValue.TryParse(value.Trim(), out var parsed) ? parsed : null)
                .Where(value => value != null && value.Quality != 0)
                .Select(value => value!.Value)
                .ToList();

            return new[] { "br", "gzip" }
                .FirstOrDefault(encoding => accepted.Contains(encoding, StringComparer.OrdinalIgnoreCase));
        }

        public async Task WriteToAsync(IResponse response, CancellationToken cancellationToken)
        {
            // Opened before any header is set, so an error isn't sent with this file's ETag.
            await using var file = File.OpenRead(_path);

            response.ContentType = _contentType;
            response.AddHeader("Content-Encoding", _encoding);
            response.AddHeader("ETag", _etag);
            response.AddHeader("Cache-Control", "public");

            var output = response.OutputWriter.AsStream(leaveOpen: true);
            var compressed = _encoding == "br"
                ? (Stream)new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true)
                : new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
            try
            {
                await file.CopyToAsync(compressed, cancellationToken).ConfigureAwait(false);

                // Not a using, which would also finish the compressed data after a failed read.
                await compressed.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Emby ends a failed response as if it were complete. With no Content-Length, the
                // browser would cache the cut-off file, so this drops the connection instead.
                response.OutputWriter.Complete(ex);

                // Frees the compressor now that the response is over. It can fail trying to write
                // its ending, which shouldn't hide the real error.
                try { await compressed.DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { }
                throw;
            }
        }
    }
}
