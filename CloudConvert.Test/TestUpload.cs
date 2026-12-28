using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CloudConvert.API;
using NUnit.Framework;

namespace CloudConvert.Test
{
  /// <summary>
  /// Uploads to a local server: whether the Content-Length is sent is decided by HttpClient, behind a mocked handler.
  /// </summary>
  public class TestUpload
  {
    // More than one buffer of a stream copy
    static readonly byte[] File = Enumerable.Range(0, 300_000).Select(i => (byte)('a' + (i % 26))).ToArray();
    static readonly JsonElement Parameters = JsonSerializer.Deserialize<JsonElement>("{\"key\":\"value\"}");

    readonly CloudConvertAPI _cloudConvertApi = new("API_KEY");

    [Test]
    public async Task UploadBytes()
    {
      using var server = new UploadServer();
      await _cloudConvertApi.UploadAsync(server.Url, File, "input.txt", Parameters, default);

      AssertUploaded(await server.Request, File);
    }

    [Test]
    public async Task UploadSeekableStream()
    {
      using var server = new UploadServer();
      using var stream = new MemoryStream(File);
      await _cloudConvertApi.UploadAsync(server.Url, stream, "input.txt", Parameters);

      AssertUploaded(await server.Request, File);
      Assert.IsTrue(stream.CanRead, "The stream must not be disposed");
    }

    [Test]
    public async Task UploadSeekableStreamFromItsPosition()
    {
      using var server = new UploadServer();
      using var stream = new MemoryStream(File) { Position = 1000 };
      await _cloudConvertApi.UploadAsync(server.Url, stream, "input.txt", Parameters);

      AssertUploaded(await server.Request, File[1000..]);
    }

    [Test]
    public async Task UploadNonSeekableStream()
    {
      using var server = new UploadServer();
      using var stream = new NonSeekableStream(File);
      await _cloudConvertApi.UploadAsync(server.Url, stream, "input.txt", Parameters);

      AssertUploaded(await server.Request, File);
      Assert.IsFalse(stream.Disposed, "The stream must not be disposed");
    }

    [Test]
    public async Task UploadEmptyNonSeekableStream()
    {
      using var server = new UploadServer();
      using var stream = new NonSeekableStream([]);
      await _cloudConvertApi.UploadAsync(server.Url, stream, "input.txt", Parameters);

      AssertUploaded(await server.Request, []);
    }

    [Test]
    public async Task UploadNonSeekableStreamWithContentLength()
    {
      using var server = new UploadServer();
      using var stream = new NonSeekableStream(File);
      await _cloudConvertApi.UploadAsync(server.Url, stream, File.Length, "input.txt", Parameters);

      AssertUploaded(await server.Request, File);
      Assert.IsFalse(stream.Disposed, "The stream must not be disposed");
    }

    [TestCase(-1)]
    [TestCase(1)]
    public void UploadWithWrongContentLength(int difference)
    {
      using var server = new UploadServer();
      using var stream = new NonSeekableStream(File);

      var exception = Assert.ThrowsAsync<WebApiException>(() => _cloudConvertApi.UploadAsync(server.Url, stream, File.Length + difference, "input.txt", Parameters));

      StringAssert.Contains("Content-Length", exception.ToString());
    }

    [Test]
    public void UploadStreamWithReadError()
    {
      using var stream = new NonSeekableStream(File) { Error = new IOException("Connection lost.") };

      var exception = Assert.ThrowsAsync<WebApiException>(() => _cloudConvertApi.UploadAsync("http://127.0.0.1:1/tasks", stream, "input.txt", Parameters));

      StringAssert.Contains("Connection lost.", exception.Message);
      Assert.AreSame(stream.Error, exception.InnerException);
    }

    [Test]
    public void UploadInvalidArguments()
    {
      Assert.ThrowsAsync<ArgumentNullException>(() => _cloudConvertApi.UploadAsync("http://127.0.0.1:1/tasks", (Stream)null, "input.txt", Parameters));
      Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _cloudConvertApi.UploadAsync("http://127.0.0.1:1/tasks", new NonSeekableStream(File), -1, "input.txt", Parameters));
    }

    static void AssertUploaded((string Headers, byte[] Body) request, byte[] file)
    {
      StringAssert.Contains($"\r\nContent-Length: {request.Body.Length}\r\n", request.Headers);
      StringAssert.DoesNotContain("Transfer-Encoding", request.Headers);

      var body = Encoding.Latin1.GetString(request.Body);
      StringAssert.Contains("name=key\r\n\r\nvalue\r\n", body);
      Assert.IsTrue(body.Contains($"name=\"file\"; filename=\"input.txt\"\r\n\r\n{Encoding.Latin1.GetString(file)}\r\n--"), "The file is not complete");
    }

    /// <summary>
    /// Accepts one request and returns its headers and body as they were sent.
    /// </summary>
    sealed class UploadServer : IDisposable
    {
      readonly TcpListener _listener = new(IPAddress.Loopback, 0);

      public UploadServer()
      {
        _listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/tasks";
        Request = AcceptAsync();
      }

      public string Url { get; }

      public Task<(string Headers, byte[] Body)> Request { get; }

      async Task<(string, byte[])> AcceptAsync()
      {
        using var client = await _listener.AcceptTcpClientAsync();
        var connection = client.GetStream();
        var received = new MemoryStream();
        var buffer = new byte[81920];
        int headersEnd = -1;
        int length = 0;

        while (headersEnd < 0 || received.Length < headersEnd + length)
        {
          int read = await connection.ReadAsync(buffer);

          if (read == 0)
          {
            break;
          }

          received.Write(buffer, 0, read);

          if (headersEnd < 0)
          {
            var text = Encoding.Latin1.GetString(received.ToArray());
            headersEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) is var end and >= 0 ? end + 4 : -1;

            if (headersEnd >= 0)
            {
              var header = text[..headersEnd].Split("\r\n").FirstOrDefault(line => line.StartsWith("Content-Length: "));
              length = header is null ? 0 : int.Parse(header["Content-Length: ".Length..]);
            }
          }
        }

        await connection.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 201 Created\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));

        var data = received.ToArray();
        return (Encoding.Latin1.GetString(data[..headersEnd]), data[headersEnd..]);
      }

      public void Dispose() => _listener.Stop();
    }

    sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
      public Exception Error { get; init; }

      public bool Disposed { get; private set; }

      public override bool CanSeek => false;

      public override long Length => throw new NotSupportedException();

      public override long Position
      {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
      }

      public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();

      public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        => Error is null ? base.CopyToAsync(destination, bufferSize, cancellationToken) : Task.FromException(Error);

      protected override void Dispose(bool disposing)
      {
        Disposed = true;
        base.Dispose(disposing);
      }
    }
  }
}
