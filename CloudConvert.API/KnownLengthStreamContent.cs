using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CloudConvert.API
{
  /// <summary>
  /// The content of a stream which can not tell its length itself (not seekable).
  /// Not a StreamContent, which disposes such a stream after sending it.
  /// </summary>
  internal sealed class KnownLengthStreamContent(Stream stream, long contentLength) : HttpContent
  {
    protected override Task SerializeToStreamAsync(Stream target, TransportContext context)
      => SerializeToStreamAsync(target, context, CancellationToken.None);

    protected override Task SerializeToStreamAsync(Stream target, TransportContext context, CancellationToken cancellationToken)
      => stream.CopyToAsync(target, cancellationToken);

    protected override bool TryComputeLength(out long length)
    {
      length = contentLength;
      return true;
    }
  }
}
