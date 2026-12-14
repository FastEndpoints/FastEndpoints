using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using static FastEndpoints.Config;

namespace FastEndpoints;

/// <summary>
/// serialization options for the endpoints
/// </summary>
[UnconditionalSuppressMessage("aot", "IL2026"), UnconditionalSuppressMessage("aot", "IL3050")]
public sealed class SerializerOptions
{
    static readonly ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> _contextOptions = new();

    string? _characterEncoding = "utf-8";
    string _jsonContentType = "application/json; charset=utf-8";
    string _problemJsonContentType = "application/problem+json; charset=utf-8";

    /// <summary>
    /// the json serializer options
    /// </summary>
    public JsonSerializerOptions Options { get; internal set; } = new JsonSerializerOptions().ConfigurePatch(); //should only be set from MapFastEndpoints() during startup

    /// <summary>
    /// this is the field name used for adding serializer errors when the serializer throws due to bad json input and the error is not concerning a
    /// particular property/field of the incoming json.
    /// </summary>
    public string SerializerErrorsField { internal get; set; } = "SerializerErrors";

    /// <summary>
    /// the charset used for responses. this will be appended to the content-type header when the <see cref="ResponseSerializer" /> func is used.
    /// defaults to <c>utf-8</c>. set to <c>null</c> to disable appending a charset.
    /// </summary>
    public string? CharacterEncoding
    {
        internal get => _characterEncoding;
        set
        {
            _characterEncoding = value;
            _jsonContentType = value is null ? "application/json" : $"application/json; charset={value}";
            _problemJsonContentType = value is null ? "application/problem+json" : $"application/problem+json; charset={value}";
        }
    }

    /// <summary>
    /// controls how the routeless integration test helpers handle unmapped json members when deserializing response dto bodies.
    /// defaults to <see cref="JsonUnmappedMemberHandling.Disallow" /> so response dto mismatches fail loudly with the received json payload.
    /// </summary>
    public JsonUnmappedMemberHandling TestResponseUnmappedMemberHandling { internal get; set; } = JsonUnmappedMemberHandling.Disallow;

    /// <summary>
    /// a function for deserializing the incoming http request body. this function will be executed for each request received if it has a json request body.
    /// the input parameters of the func are as follows:
    /// <code>
    /// HttpRequest : the incoming request
    /// Type : the type of the request dto which the request body will be deserialized into
    /// JsonSerializerContext? : json serializer context if code generation is used
    /// CancellationToken : a cancellation token
    /// </code>
    /// </summary>
    public Func<HttpRequest, Type, JsonSerializerContext?, CancellationToken, ValueTask<object?>> RequestDeserializer { internal get; set; }
        = (req, tReqDto, jCtx, cancellation)
              => req.ReadFromJsonAsync(
                  type: tReqDto,
                  options: GetOptions(jCtx),
                  cancellationToken: cancellation);

    /// <summary>
    /// a function for writing serialized response dtos to the response body.
    /// this function will be executed whenever a json response is being sent to the client.
    /// you should set the content-type and write directly to the http response body stream in this function.
    /// the parameters of the func are as follows:
    /// <code>
    /// HttpResponse : the http response object.
    /// object : the response dto to be serialized.
    /// string : the response content-type.
    /// JsonSerializerContext? : json serializer context if code generation is used.
    /// CancellationToken : a cancellation token.
    /// </code>
    /// <para>example:</para>
    /// <code>
    /// config.ResponseSerializer = (rsp, dto, cType, jCtx , ct) =>
    /// {
    ///     rsp.ContentType = cType;
    ///     return rsp.WriteAsync(Newtonsoft.Json.JsonConvert.SerializeObject(dto), ct);
    /// };
    /// </code>
    /// </summary>
    public Func<HttpResponse, object?, string, JsonSerializerContext?, CancellationToken, Task> ResponseSerializer { internal get; set; }
        = (rsp, dto, contentType, jCtx, cancellation)
              => dto is null
                     ? Task.CompletedTask
                     : rsp.WriteAsJsonAsync(
                         value: dto,
                         options: GetOptions(jCtx),
                         contentType: GetContentTypeWithCharset(contentType),
                         cancellationToken: cancellation);

    // Endpoint contexts own read-only options. Apply the same patch contract to a copy once per context.
    static JsonSerializerOptions GetOptions(JsonSerializerContext? context)
        => context is null
               ? SerOpts.Options
               : _contextOptions.GetValue(context, static ctx => new JsonSerializerOptions(ctx.Options).ConfigurePatch());

    static string GetContentTypeWithCharset(string contentType)
        => contentType switch
        {
            "application/json" => SerOpts._jsonContentType,
            "application/problem+json" => SerOpts._problemJsonContentType,
            _ => SerOpts._characterEncoding is null ? contentType : $"{contentType}; charset={SerOpts._characterEncoding}"
        };
}