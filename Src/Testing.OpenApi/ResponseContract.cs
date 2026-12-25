using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using static FastEndpoints.Testing.ResponseContractException;
using static FastEndpoints.Testing.ResponseContractFailure;

namespace FastEndpoints.Testing;

/// <summary>A reusable snapshot of one published document for one in-process origin and path base.</summary>
public sealed class ResponseContract
{
    readonly Uri _origin;
    readonly string _label;
    readonly JsonElement _document;
    readonly OperationIndex _operations;
    readonly int _maxBytes;
    readonly ConcurrentDictionary<JsonElement, Lazy<ResponseSchema>> _schemas = new();

    internal ResponseContract(Uri origin, string label, string pathBase, int maxBytes, byte[] bytes)
    {
        _origin = origin;
        _label = Regex.IsMatch(label, @"\Av[0-9]+(?:\.[0-9]+)?\z") && label.Length <= 24 ? label : "OpenAPI";
        _maxBytes = maxBytes;
        using var json = ResponseBody.Parse(bytes, true);
        try
        {
            _document = json.RootElement.Clone();
            var version = _document.GetProperty("openapi"u8).GetString();
            if (version is null || !Regex.IsMatch(version, @"\A3\.[12]\.[0-9]+\z"))
                throw Unsupported("Publish an OpenAPI 3.1 or 3.2 JSON document.");

            if (_document.TryGetProperty("jsonSchemaDialect"u8, out var dialect))
                OpenApiDocumentRules.CheckDialect(dialect.GetString());

            _operations = new(_document.GetProperty("paths"u8), pathBase);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or ArgumentException or NotSupportedException)
        {
            throw new ResponseContractException(Setup, "Invalid OpenAPI document. Check the version, paths and path templates.");
        }
    }

    /// <summary>
    /// Create fresh options for one client. Validation wraps handlers added by configure and checks the final response.
    /// Use an ordinary client for streams, downloads and deliberately undocumented requests.
    /// </summary>
    public ClientOptions CreateClientOptions(Action<ClientOptions>? configure = null)
    {
        var options = new ClientOptions { BaseAddress = _origin };
        options.AddHandlers(new Handler(this));
        configure?.Invoke(options);

        return options;
    }

    JsonElement Resolve(JsonElement value, string kind)
    {
        for (var i = 0; value.TryGetProperty("$ref"u8, out var reference); i++)
        {
            if (i >= 64)
                throw Unsupported("Cyclic or excessively deep component reference.");

            if (OpenApiDocumentRules.Pointer(reference, kind) is not [_, _, var name])
                throw Unsupported("Expected a reference to a component of the correct kind.");

            value = _document.GetProperty("components"u8).GetProperty(kind).GetProperty(name);
        }

        return value;
    }

    async Task ValidateAsync(HttpResponseMessage message, CancellationToken ct)
    {
        var request = message.RequestMessage;
        var method = request?.Method.Method ?? "-";
        var status = (int)message.StatusCode;
        var template = "-";
        var media = "-";
        var metadataOnly = method == "HEAD" || status == 304;
        try
        {
            ct.ThrowIfCancellationRequested();
            var validator = SelectSchema();
            ct.ThrowIfCancellationRequested();
            using var deadline = ResponseBody.CreateReadDeadline(ct);
            try
            {
                if (validator is null)
                    await ResponseBody.RequireEmptyAsync(message, metadataOnly, deadline.Token);
                else
                {
                    var bytes = await ResponseBody.BufferAsync(message, _maxBytes, deadline.Token);
                    ct.ThrowIfCancellationRequested();
                    using var body = ResponseBody.Parse(bytes, false);
                    validator.Validate(bytes, body.RootElement);
                }
            }
            catch (OperationCanceledException) when (ResponseBody.ReadTimedOut(deadline, ct))
            {
                throw ResponseBody.ReadTimeout("Response body");
            }

            ct.ThrowIfCancellationRequested();
        }
        catch (ResponseContractException e)
        {
            ct.ThrowIfCancellationRequested();
            throw e.WithContext($"{Safe(method)} {Safe(template)}   {status}   {Safe(media)}   document {_label}");
        }

        ResponseSchema? SelectSchema()
        {
            if (request?.RequestUri is not { IsAbsoluteUri: true } uri || uri.Scheme != _origin.Scheme ||
                uri.IdnHost != _origin.IdnHost || uri.Port != _origin.Port || uri.UserInfo.Length != 0 ||
                request.Headers.Host is { } host && !host.Equals(uri.Authority, StringComparison.OrdinalIgnoreCase) &&
                !host.Equals($"{uri.Host}:{uri.Port}", StringComparison.OrdinalIgnoreCase))
                throw Unsupported("Preserve the final request and its original origin.");

            try
            {
                var responses = _operations.Match(uri, method, out template);
                if (!responses.TryGetProperty(status.ToString(CultureInfo.InvariantCulture), out var entry) &&
                    !responses.TryGetProperty($"{status / 100}XX", out entry) && !responses.TryGetProperty("default"u8, out entry))
                    throw new ResponseContractException(UndocumentedStatus, "The status is not documented for this operation.");

                entry = Resolve(entry, "responses");
                if (status == 101 || method == "CONNECT" && message.IsSuccessStatusCode)
                    throw Unsupported("Use an ordinary client for protocol switches and tunnels.");
                if (status is < 200 or 204 or 205)
                    return null;

                var selected = ResponseMedia.Select(entry, message, metadataOnly, out media);
                if (metadataOnly || selected.ValueKind == JsonValueKind.Undefined)
                    return null;

                selected = Resolve(selected, "mediaTypes");
                if (selected.TryGetProperty("itemSchema"u8, out _) || !selected.TryGetProperty("schema"u8, out var schema))
                    throw Unsupported("Publish a JSON response schema. Use an ordinary client for streams.");

                // Share bare component references across operations. Sibling assertions need their own entry.
                if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("$ref"u8, out var reference) &&
                    schema.GetPropertyCount() == 1 && OpenApiDocumentRules.Pointer(reference, "schemas") is [_, _, var name])
                    schema = _document.GetProperty("components"u8).GetProperty("schemas"u8).GetProperty(name);

                return _schemas.GetOrAdd(schema, static (key, doc) => new(() => new(doc, key)), _document).Value;
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException)
            {
                throw Unsupported("Invalid response declaration or unresolved local reference.");
            }
        }
    }

    sealed class Handler(ResponseContract contract) : DelegatingHandler
    {
        ResponseContract? _contract = contract;

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new NotSupportedException("Use SendAsync for response contract validation.");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var current = _contract ?? throw new ObjectDisposedException(nameof(Handler));
            var response = await base.SendAsync(request, cancellationToken);
            try
            {
                await current.ValidateAsync(response, cancellationToken);

                return response;
            }
            catch
            {
                response.Dispose();

                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            // A cached WAF retains disposed clients until the factory is disposed.
            _contract = null;
            base.Dispose(disposing);
        }
    }
}