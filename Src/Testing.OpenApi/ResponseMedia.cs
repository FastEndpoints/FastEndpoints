using System.Net.Http.Headers;
using System.Text.Json;
using static FastEndpoints.Testing.ResponseContractFailure;
using static Microsoft.Net.Http.Headers.HeaderUtilities;

namespace FastEndpoints.Testing;

static class ResponseMedia
{
    internal static MediaTypeHeaderValue? ContentType(HttpContentHeaders headers)
    {
        var type = headers.ContentType;

        return type?.MediaType is { } name && !name.Contains('*') && !InvalidParameters(type) &&
               headers.NonValidated.TryGetValues("Content-Type", out var values) && values.Count == 1 &&
               MediaTypeHeaderValue.TryParse(values.First(), out _) ? type : null;
    }

    internal static bool IsJson(MediaTypeHeaderValue? type)
        => type?.MediaType is { } name &&
           (name.Equals("application/json", StringComparison.OrdinalIgnoreCase) || name.EndsWith("+json", StringComparison.OrdinalIgnoreCase)) &&
           (type.CharSet is null || UnescapeAsQuotedString(type.CharSet).Equals("utf-8", StringComparison.OrdinalIgnoreCase));

    internal static JsonElement Select(JsonElement response, HttpResponseMessage message, bool metadataOnly, out string media)
    {
        var headers = message.Content.Headers;
        media = headers.ContentType?.MediaType?.ToLowerInvariant() ?? "-";

        if (!metadataOnly)
            RequireBufferedRepresentation(headers, media);
        else if (!headers.Contains("Content-Type"))
            return default; // HEAD and 304 may omit representation headers.

        if (!response.TryGetProperty("content"u8, out var content) || content.GetPropertyCount() == 0)
            return default;

        var type = ContentType(headers);
        if (type is null)
            throw new ResponseContractException(MediaMismatch, "Expected one valid Content-Type.");

        var best = (0, 0);
        var tie = false;
        JsonElement selected = default;
        foreach (var property in content.EnumerateObject())
        {
            if (!MediaTypeHeaderValue.TryParse(property.Name, out var declared) || InvalidParameters(declared))
                throw ResponseContractException.Unsupported("Invalid media declaration.");

            var range = declared.MediaType!;
            var rank = range.Equals(media, StringComparison.OrdinalIgnoreCase) ? 3 :
                       range.Equals(media[..media.IndexOf('/')] + "/*", StringComparison.OrdinalIgnoreCase) ? 2 :
                       range == "*/*" ? 1 : 0;
            if (rank == 0 || !declared.Parameters.All(p => type.Parameters.Any(a => Matches(p, a))))
                continue;

            var score = (rank, declared.Parameters.Count);
            var comparison = score.CompareTo(best);
            if (comparison < 0)
                continue;

            tie = comparison == 0;
            best = score;
            selected = property.Value;
        }

        if (tie)
            throw ResponseContractException.Unsupported("Multiple media declarations matched equally.");
        if (selected.ValueKind == JsonValueKind.Undefined)
            throw new ResponseContractException(MediaMismatch, "Content-Type is not documented for this response.");
        if (!metadataOnly && !IsJson(type))
            throw ResponseContractException.Unsupported("Only finite UTF-8 JSON representations can be validated.");

        return selected;
    }

    static void RequireBufferedRepresentation(HttpContentHeaders headers, string media)
    {
        if (media is "text/event-stream" or "application/x-ndjson" or "application/ndjson" or
            "application/json-seq" or "application/octet-stream" || media.StartsWith("multipart/", StringComparison.Ordinal) ||
            headers.ContentDisposition is { } disposition && (disposition.FileName is not null || disposition.FileNameStar is not null ||
                                                               disposition.DispositionType.Equals("attachment", StringComparison.OrdinalIgnoreCase)))
            throw ResponseContractException.Unsupported("Use an ordinary client for downloads and streams.");

        if (headers.ContentEncoding.Count != 0)
            throw ResponseContractException.Unsupported("Decode the content before validating it.");
    }

    static bool InvalidParameters(MediaTypeHeaderValue value)
        => value.Parameters.Any(p => p.Value is null) ||
           value.Parameters.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.Parameters.Count;

    static bool Matches(NameValueHeaderValue declared, NameValueHeaderValue actual)
        => declared.Name.Equals(actual.Name, StringComparison.OrdinalIgnoreCase) &&
           UnescapeAsQuotedString(declared.Value).Equals(UnescapeAsQuotedString(actual.Value),
                                                        actual.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}