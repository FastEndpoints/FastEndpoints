using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace OpenApi;

public sealed partial class ResponseContractTests
{
    [Theory]
    [InlineData("GET", "/base/ORDERS/fixed/", 200, null)]
    [InlineData("GET", "/base/orders/2abc", 201, null)]
    [InlineData("GET", "/base/orders/2", 202, null)]
    [InlineData("GET", "/base/orders/a%2Fb?q=3", 202, null)]
    [InlineData("GET", "/base/orders/a%252Fb", 202, UnsupportedContract)]
    [InlineData("GET", "/baseball/orders/fixed", 200, UnmatchedOperation)]
    [InlineData("GET", "/base/orders//", 202, UnmatchedOperation)]
    [InlineData("GET", "/base/orders/2abc3", 201, UnmatchedOperation)]
    [InlineData("POST", "/base/orders/fixed", 202, UnmatchedOperation)]
    [InlineData("POST", "/base/orders/one", 203, null)]
    [InlineData("HEAD", "/base/orders/fixed", 200, UnmatchedOperation)]
    [InlineData("QUERY", "/", 204, UnmatchedOperation)]
    [InlineData("QUERY", "/base", 204, null)]
    [InlineData("QUERY", "/BASE", 204, null)]
    [InlineData("QUERY", "/base//", 204, UnmatchedOperation)]
    [InlineData("GET", "/base/literal/other", 200, UnmatchedOperation)]
    [InlineData("GET", "/base/literal/%7Bid%7D", 200, null)]
    [InlineData("GET", "https://other.local/base/orders/fixed", 200, UnsupportedContract)]
    [InlineData("GET", "/base/orders/50%25", 202, null)]
    public async Task selects_the_path_before_the_verb(string method, string url, int status, ResponseContractFailure? failure)
    {
        const string document = """
            {"openapi":"3.2.0","paths":{
              "/orders/{id}":{"get":{"responses":{"202":{}}},"post":{"responses":{"203":{}}}},
              "/orders/2{refererID}":{"get":{"responses":{"201":{}}}},
              "/orders/{id}3":{"get":{"responses":{"201":{}}}},
              "/literal/%7Bid%7D":{"get":{"responses":{"200":{}}}},
              "/orders/fixed":{"get":{"responses":{"200":{}}}},
              "/":{"query":{"responses":{"204":{}}}}
            }}
            """;
        using var client = await Client(document, _ => new((HttpStatusCode)status), "/base");
        using var request = new HttpRequestMessage(new(method), url);
        if (failure.HasValue)
            await Fails(() => client.SendAsync(request), failure.Value);
        else
        {
            using var result = await client.SendAsync(request);
            ((int)result.StatusCode).ShouldBe(status);
        }
    }

    [Theory]
    [InlineData("localhost:80", true)]
    [InlineData("other.example", false)]
    [InlineData("localhost:8080", false)]
    public async Task explicit_host_must_match_the_document_origin(string host, bool matches)
    {
        using var client = await Client(Document("true"), _ => Json("1"));
        client.DefaultRequestHeaders.Host = host;
        if (matches)
            (await client.GetStringAsync("/")).ShouldBe("1");
        else
            await Fails(() => client.GetAsync("/"), UnsupportedContract);
    }

    [Theory]
    [InlineData(200, "application/json", "1", null)]
    [InlineData(200, "application/json", "2", SchemaViolation)]
    [InlineData(201, "application/json", "2", null)]
    [InlineData(201, "application/problem+json", "3", null)]
    [InlineData(201, "model/test+json", "4", null)]
    [InlineData(202, "application/json", "", null)]
    [InlineData(202, "application/json", "2", BodyMismatch)]
    [InlineData(200, "application/problem+json", "1", MediaMismatch)]
    [InlineData(400, "application/problem+json", "null", null)]
    [InlineData(400, "application/json", "null", MediaMismatch)]
    [InlineData(401, "application/json", "", null)]
    [InlineData(403, "application/json", "null", BodyMismatch)]
    [InlineData(500, "application/json", "5", null)]
    [InlineData(204, "application/json", "2", BodyMismatch)]
    [InlineData(205, "application/json", "", null)]
    [InlineData(304, "application/json", "", null)]
    [InlineData(200, "application/json", " ", BodyMismatch)]
    [InlineData(200, "application/json", "1 2", BodyMismatch)]
    [InlineData(200, "application/json", """{"a":1,"a":2}""", BodyMismatch)]
    [InlineData(200, "application/json", "", BodyMismatch)]
    [InlineData(103, "application/json", "", null)]
    [InlineData(103, "application/json", "5", BodyMismatch)]
    [InlineData(101, "application/json", "5", UnsupportedContract)]
    public async Task selects_status_media_and_presence(int status, string media, string body, ResponseContractFailure? failure)
    {
        const string document = """
            {"openapi":"3.1.1","paths":{"/":{"get":{"responses":{
              "200":{"content":{"application/json":{"schema":{"const":1}}}},
              "202":{"content":{}},
              "2XX":{"content":{"application/json":{"schema":{"const":2}},"application/*":{"schema":{"const":3}},"*/*":{"schema":{"const":4}}}},
              "400":{"content":{"application/problem+json":{"schema":{"type":"null"}}}},
              "4XX":{},
              "default":{"content":{"application/json":{"schema":{"const":5}}}}
            }}}}}
            """;
        using var client = await Client(document, _ => Json(body, status, media));
        if (failure.HasValue)
            await Fails(() => client.GetAsync("/"), failure.Value);
        else
        {
            using var response = await client.GetAsync("/");
            (await response.Content.ReadAsStringAsync()).ShouldBe(body);
        }
    }

    [Fact]
    public async Task an_upgrade_advertisement_still_has_a_response_body()
    {
        var reply = Json("1", 426);
        reply.Headers.Upgrade.Add(new("h2c"));
        using var client = await Client(Document("""{"const":1}""").Replace("200", "426"), _ => reply);
        using var response = await client.GetAsync("/");
        response.StatusCode.ShouldBe(HttpStatusCode.UpgradeRequired);
        (await response.Content.ReadAsStringAsync()).ShouldBe("1");
    }

    [Theory]
    [InlineData(200, "text/event-stream", UnsupportedContract)]
    [InlineData(200, "application/x-ndjson", UnsupportedContract)]
    [InlineData(200, "application/octet-stream", UnsupportedContract)]
    [InlineData(200, "multipart/mixed", UnsupportedContract)]
    [InlineData(200, "application/json", UnsupportedContract)]
    [InlineData(400, "application/json", UndocumentedStatus)]
    public async Task uncheckable_responses_are_disposed_without_reading(int code, string type, ResponseContractFailure failure)
    {
        var content = new Probe("1");
        content.Headers.ContentType = new(type);
        using var client = await Client(Document("{}").Replace("\"schema\"", "\"itemSchema\""), _ => new((HttpStatusCode)code) { Content = content });
        await Fails(() => client.GetAsync("/"), failure);
        content.Reads.ShouldBe(0);
        content.Disposals.ShouldBe(1);
    }

    [Theory]
    [InlineData("1234", false, false)]
    [InlineData("12345", false, false)]
    [InlineData("1234", true, false)]
    [InlineData("12345", true, false)]
    [InlineData("1234", false, true)]
    [InlineData("12345", false, true)]
    public async Task bounds_known_unknown_and_prebuffered_content(string value, bool known, bool buffered)
    {
        var content = new Probe(value) { Headers = { ContentType = new("application/json") } };
        if (known)
            content.Headers.ContentLength = value.Length;
        if (buffered)
        {
            await content.LoadIntoBufferAsync();
            var stream = await content.ReadAsStreamAsync();
            stream.Position = stream.Length;
            content.Headers.ContentLength = 1;
        }

        var reply = new HttpResponseMessage { Content = content };
        reply.TrailingHeaders.Add("X-Test", "trailer");
        using var client = await Client(Document("{}"), _ => reply, limit: 4);
        if (value.Length > 4)
        {
            await Fails(() => client.GetAsync("/"), LimitExceeded);
            if (known)
                content.Reads.ShouldBe(0);
        }
        else
        {
            using var result = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
            result.ShouldBeSameAs(reply);
            result.Content.ShouldBeSameAs(content);
            result.TrailingHeaders.GetValues("X-Test").Single().ShouldBe("trailer");
            (await result.Content.ReadAsStringAsync()).ShouldBe(value);
            (await result.Content.ReadAsStringAsync()).ShouldBe(value);
            (await result.Content.ReadFromJsonAsync<int>()).ShouldBe(1234);
            content.Reads.ShouldBe(1);
            content.Disposals.ShouldBe(0);
        }

        content.Disposals.ShouldBe(1);
    }

    [Fact]
    public async Task an_inner_handler_can_open_a_nonseekable_stream_before_validation()
    {
        var pipe = new System.IO.Pipelines.Pipe();
        await pipe.Writer.WriteAsync("123"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        var content = new StreamContent(pipe.Reader.AsStream()) { Headers = { ContentType = new("application/json") } };
        content.Headers.Add("X-Content", "preserved");
        await content.ReadAsStreamAsync();
        using var client = await Client(Document("""{"const":123}"""), _ => new() { Content = content });
        using var response = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
        response.Content.Headers.GetValues("X-Content").Single().ShouldBe("preserved");
        (await response.Content.ReadFromJsonAsync<int>()).ShouldBe(123);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task a_preopened_stream_replays_only_the_validated_bytes(int limit)
    {
        var content = new StreamContent(new MemoryStream("91"u8.ToArray()) { Position = 1 }) { Headers = { ContentType = new("application/json") } };
        await content.ReadAsStreamAsync();
        using var client = await Client(Document("""{"const":1}"""), _ => new() { Content = content }, limit: limit);
        using var response = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
        (await response.Content.ReadFromJsonAsync<int>()).ShouldBe(1);
    }

    [Theory]
    [InlineData("stream")]
    [InlineData("bytes")]
    [InlineData("memory")]
    [InlineData("custom")]
    public async Task a_preopened_stream_cannot_replace_the_buffered_response(string source)
    {
        var backing = "1"u8.ToArray();
        HttpContent content = source switch
        {
            "stream" => new StreamContent(new MemoryStream(backing)),
            "bytes" => new ByteArrayContent(backing),
            "memory" => new ReadOnlyMemoryContent(backing),
            _ => new Probe("1", stream: new MemoryStream(backing))
        };
        content.Headers.ContentType = new("application/json");
        await content.ReadAsStreamAsync();
        await content.LoadIntoBufferAsync();
        backing[0] = (byte)'2';

        using var client = await Client(Document("""{"const":1}"""), _ => new() { Content = content });
        using var response = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
        (await response.Content.ReadFromJsonAsync<int>()).ShouldBe(1);
    }

    [Fact]
    public void caller_cancellation_takes_precedence_over_an_expired_read_deadline()
    {
        using var caller = new CancellationTokenSource();
        using var deadline = ResponseBody.CreateReadDeadline(caller.Token);
        ResponseBody.ReadTimedOut(deadline, caller.Token).ShouldBeFalse();

        deadline.Cancel();
        ResponseBody.ReadTimedOut(deadline, caller.Token).ShouldBeTrue();

        caller.Cancel();
        ResponseBody.ReadTimedOut(deadline, caller.Token).ShouldBeFalse();
    }

    [Theory]
    [InlineData(200)]
    [InlineData(304)]
    public async Task cancellation_and_transport_faults_dispose_once_and_survive_validation(int status)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var content = new Probe(null) { Headers = { ContentType = new("application/json") } };
        if (status == 304)
            content.Headers.ContentLength = 123;

        using var client = await Client(Document("{}").Replace("200", status.ToString()), _ => new((HttpStatusCode)status) { Content = content });
        var send = client.GetAsync("/", cts.Token);
        await content.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => send.WaitAsync(TimeSpan.FromSeconds(3)));
        content.Disposals.ShouldBe(1);
        using var broken = await Client(Document("{}"), _ => throw new IOException("transport"));
        await Should.ThrowAsync<IOException>(() => broken.GetAsync("/"));
        Should.Throw<NotSupportedException>(() => client.Send(new(HttpMethod.Get, "/")));
    }

    [Fact]
    public async Task cancellation_stops_waiting_for_content_that_ignores_the_token()
    {
        using var cts = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = new Probe(null, gate.Task) { Headers = { ContentType = new("application/json") } };
        using var client = await Client(Document("{}"), _ => new() { Content = content });
        try
        {
            var send = client.GetAsync("/", cts.Token);
            await content.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await cts.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(() => send.WaitAsync(TimeSpan.FromSeconds(3)));
            content.Disposals.ShouldBe(1);
        }
        finally
        {
            gate.SetResult();
        }
    }

    [Theory]
    [InlineData("HEAD", 200)]
    [InlineData("GET", 304)]
    public async Task representation_length_does_not_imply_a_body(string method, int code)
    {
        var doc = Document("false").Replace("\"get\"", "\"" + method.ToLowerInvariant() + "\"").Replace("200", code.ToString());
        using var client = await Client(doc, req =>
        {
            var reply = Json(req.RequestUri!.Query.Length == 0 ? "" : "x", code);
            reply.Content.Headers.ContentLength = 123;

            return reply;
        });

        using var response = await client.SendAsync(new(new(method), "/"));
        response.Content.Headers.ContentLength.ShouldBe(123);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        await Fails(() => client.SendAsync(new(new(method), "/?bad")), BodyMismatch);
    }

    [Theory]
    [InlineData("HEAD", 200)]
    [InlineData("GET", 304)]
    public async Task representation_type_may_be_omitted_but_must_match_when_supplied(string method, int code)
    {
        var doc = Document("false").Replace("\"get\"", "\"" + method.ToLowerInvariant() + "\"").Replace("200", code.ToString());
        using var client = await Client(doc, req => req.RequestUri!.Query.Length == 0 ? new((HttpStatusCode)code) : Json("", code, "text/html"));
        using var response = await client.SendAsync(new(new(method), "/"));
        response.Content.Headers.ContentType.ShouldBeNull();
        await Fails(() => client.SendAsync(new(new(method), "/?bad")), MediaMismatch);
    }

    [Theory]
    [InlineData("HEAD", 200, "Missing")]
    [InlineData("GET", 204, "Missing")]
    [InlineData("GET", 204, "ok/extra")]
    [InlineData("GET", 205, "Missing")]
    [InlineData("GET", 304, "Missing")]
    public async Task bodyless_responses_still_require_a_resolvable_response(string method, int status, string target)
    {
        var doc = """
            {"openapi":"3.2.0","paths":{"/":{"get":{"responses":{"200":{"$ref":"#/components/responses/TARGET"}}}}},
             "components":{"responses":{"ok":{"description":"OK"}}}}
            """.Replace("\"get\"", "\"" + method.ToLowerInvariant() + "\"").Replace("200", status.ToString()).Replace("TARGET", target);
        using var client = await Client(doc, _ => new((HttpStatusCode)status));
        using var request = new HttpRequestMessage(new(method), "/");
        await Fails(() => client.SendAsync(request), UnsupportedContract);
    }

    [Theory]
    [InlineData("application/json; profile=first", "1", null)]
    [InlineData("application/json; profile=\"fi\\rst\"", "2", SchemaViolation)]
    [InlineData("application/json; profile=second", "2", null)]
    [InlineData("application/json; profile=first; v=1", "1", UnsupportedContract)]
    [InlineData("application/json; profile=first; v=2", "3", null)]
    [InlineData("application/json; charset=utf-16", "2", UnsupportedContract)]
    [InlineData("application/json; charset=utf-8; charset=utf-8", "2", MediaMismatch)]
    [InlineData("application/json; profile", "2", MediaMismatch)]
    [InlineData(null, "2", MediaMismatch)]
    public async Task media_parameters_affect_precedence(string? type, string value, ResponseContractFailure? failure)
    {
        const string doc = """
            {"openapi":"3.2.0","paths":{"/":{"get":{"responses":{"200":{"content":{
              "application/json; profile=first":{"schema":{"const":1}},
              "application/json; v=1":{"schema":false},
              "application/json; v=2":{"schema":false},
              "application/json; profile=first; v=2":{"schema":{"const":3}},
              "application/json":{"schema":{"const":2}}
            }}}}}}}
            """;
        using var client = await Client(doc, _ =>
        {
            var response = Json(value);
            response.Content.Headers.ContentType = type is null ? null : System.Net.Http.Headers.MediaTypeHeaderValue.Parse(type);

            return response;
        });
        if (failure.HasValue)
            await Fails(() => client.GetAsync("/"), failure.Value);
        else
            (await client.GetStringAsync("/")).ShouldBe(value);
    }

    [Fact]
    public async Task rejects_malformed_utf8_compression_and_missing_schema()
    {
        using var invalid = await Client(Document("{}"), _ => new()
        {
            Content = new ByteArrayContent([34, 0xff, 34]) { Headers = { ContentType = new("application/json") } }
        });
        await Fails(() => invalid.GetAsync("/"), BodyMismatch);
        using var compressed = await Client(Document("{}"), _ =>
        {
            var response = Json("1");
            response.Content.Headers.ContentEncoding.Add("gzip");

            return response;
        });
        await Fails(() => compressed.GetAsync("/"), UnsupportedContract);
        using var missing = await Client(Document("{}").Replace("\"schema\":{}", ""), _ => Json("null"));
        await Fails(() => missing.GetAsync("/"), UnsupportedContract);
    }

    sealed class Probe(string? value, Task? pending = null, Stream? stream = null) : HttpContent
    {
        public int Reads;
        public int Disposals;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<Stream> CreateContentReadStreamAsync()
            => stream is null ? base.CreateContentReadStreamAsync() : Task.FromResult(stream);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            Reads++;
            Started.TrySetResult();
            if (pending is not null)
                await pending;
            else if (value is null)
                await Task.Delay(Timeout.Infinite, ct);
            else
                await stream.WriteAsync(Encoding.UTF8.GetBytes(value), ct);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, default);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }

        protected override void Dispose(bool disposing)
        {
            Disposals++;
            base.Dispose(disposing);
        }
    }
}