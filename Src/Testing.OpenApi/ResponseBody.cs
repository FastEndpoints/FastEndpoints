using System.Net;
using System.Text;
using System.Text.Json;
using static FastEndpoints.Testing.ResponseContractFailure;

namespace FastEndpoints.Testing;

static class ResponseBody
{
    const int ReadTimeoutSeconds = 30;
    static readonly UTF8Encoding _utf8 = new(false, true);

    internal static CancellationTokenSource CreateReadDeadline(CancellationToken caller)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
        deadline.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));

        return deadline;
    }

    internal static bool ReadTimedOut(CancellationTokenSource deadline, CancellationToken caller)
        => deadline.IsCancellationRequested && !caller.IsCancellationRequested;

    internal static ResponseContractException ReadTimeout(string subject)
        => new(LimitExceeded, $"{subject} read exceeded {ReadTimeoutSeconds} seconds.");

    internal static async Task<byte[]> BufferAsync(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        var content = response.Content;
        if (content.Headers.ContentLength > limit)
            throw ResponseContractException.Limit();

        // A fresh buffer enforces the limit even when a handler already buffered the source.
        using var snapshot = new Snapshot(content);
        var keepContent = content is not (StreamContent or ByteArrayContent or ReadOnlyMemoryContent);
        try
        {
            if (keepContent)
                await content.LoadIntoBufferAsync(limit, ct).WaitAsync(ct);

            await snapshot.LoadIntoBufferAsync(limit, ct).WaitAsync(ct);
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw ResponseContractException.Limit();
        }

        var bytes = await snapshot.ReadAsByteArrayAsync(ct);
        if (keepContent && await CanReplayAsync(content, bytes, ct))
            return bytes;

        var replay = new ByteArrayContent(bytes);
        foreach (var header in content.Headers.NonValidated)
            replay.Headers.TryAddWithoutValidation(header.Key, header.Value);

        response.Content = replay;
        content.Dispose();

        return bytes;
    }

    // An inner handler can open a stream over different bytes of exactly the same length.
    static async Task<bool> CanReplayAsync(HttpContent content, byte[] bytes, CancellationToken ct)
    {
        Stream stream;
        try
        {
            stream = content.ReadAsStream(ct);
        }
        catch (HttpRequestException)
        {
            // An inner handler already requested the stream asynchronously.
            stream = await content.ReadAsStreamAsync(ct).WaitAsync(ct);
        }

        if (stream is not MemoryStream { CanSeek: true } memory || memory.Length != bytes.Length || !memory.ToArray().AsSpan().SequenceEqual(bytes))
            return false;

        memory.Position = 0;

        return true;
    }

    sealed class Snapshot(HttpContent source) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => source.CopyToAsync(stream, context);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
            => source.CopyToAsync(stream, context, ct);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }
    }

    internal static async Task RequireEmptyAsync(HttpResponseMessage response, bool metadataOnly, CancellationToken ct)
    {
        var content = response.Content;
        // HEAD and 304 can advertise the representation length even when no bytes follow.
        var length = metadataOnly ? content.Headers.ContentLength : null;
        if (length > 1)
            content.Headers.ContentLength = null;

        try
        {
            if ((await BufferAsync(response, 1, ct)).Length == 0)
                return;
        }
        catch (ResponseContractException e) when (e.Failure == LimitExceeded) { }
        finally
        {
            if (length > 1)
                response.Content.Headers.ContentLength = length;
        }

        throw new ResponseContractException(BodyMismatch, "Expected an empty response body.");
    }

    internal static JsonDocument Parse(byte[] bytes, bool document)
    {
        try
        {
            _ = _utf8.GetCharCount(bytes);
            return JsonDocument.Parse(bytes, new() { MaxDepth = document ? 128 : 64, AllowDuplicateProperties = false });
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw document
                      ? new ResponseContractException(Setup, "Expected a UTF-8 OpenAPI JSON document with unique keys and depth at most 128.")
                      : new ResponseContractException(BodyMismatch, "Expected one UTF-8 JSON value with unique keys and depth at most 64.");
        }
    }
}