using System.Text.Json;
using System.Text.RegularExpressions;
using static FastEndpoints.Testing.ResponseContractFailure;

namespace FastEndpoints.Testing;

sealed class OperationIndex
{
    readonly Dictionary<string, Route> _concrete = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Route> _templates = [];
    readonly string[] _base;

    internal OperationIndex(JsonElement paths, string pathBase)
    {
        _base = Segments(pathBase);
        var shapes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in paths.EnumerateObject())
        {
            var path = property.Name;
            var item = property.Value;
            if (path.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!path.StartsWith('/') || path.Contains('?') || path.Contains('#') || item.ValueKind != JsonValueKind.Object)
                throw new ResponseContractException(Setup, "Invalid OpenAPI path item.");

            var route = new Route(path, item);
            var key = Key(route.Shape);
            if (!shapes.Add(key))
                throw new ResponseContractException(Setup, "OpenAPI paths collide after normalization.");

            if (route.Parameters.Count == 0)
                _concrete.Add(key, route);
            else
                _templates.Add(route);
        }

        _templates.Sort((a, b) => string.CompareOrdinal(a.Precedence, b.Precedence));
    }

    internal JsonElement Match(Uri uri, string method, out string template)
    {
        ReadOnlySpan<string> parts = Segments(uri.AbsolutePath);
        if (!parts.StartsWith(_base, StringComparer.OrdinalIgnoreCase))
            throw new ResponseContractException(UnmatchedOperation, "The final path is outside the configured path base.");

        var path = parts[_base.Length..];
        if (!_concrete.TryGetValue(Key(path), out var best))
        {
            foreach (var candidate in _templates)
            {
                if (best is not null && candidate.Precedence != best.Precedence)
                    break;

                if (!candidate.Matches(path))
                    continue;

                if (best is not null)
                    throw new ResponseContractException(UnmatchedOperation, "Multiple OpenAPI paths matched with equal precedence.");

                best = candidate;
            }
        }

        if (best is null)
            throw new ResponseContractException(UnmatchedOperation, "No published path matched the final request.");

        template = best.Path;
        if (best.Item.TryGetProperty("$ref"u8, out _))
            throw ResponseContractException.Unsupported("Referenced path items are unsupported. Publish an inline path item.");

        if (method is "GET" or "POST" or "DELETE" or "PUT" or "PATCH" or "OPTIONS" or "HEAD" or "TRACE" or "QUERY" &&
            best.Item.TryGetProperty(method.ToLowerInvariant(), out var op) ||
            best.Item.TryGetProperty("additionalOperations"u8, out var other) && other.TryGetProperty(method, out op))
            return op.GetProperty("responses"u8);

        throw new ResponseContractException(UnmatchedOperation, "The matched path does not declare this method.");
    }

    // Distinguish the root from a single empty segment. Control characters cannot appear in decoded paths.
    static string Key(ReadOnlySpan<string> segments)
        => segments.IsEmpty ? "\u0002" : string.Join('\0', segments);

    static string[] Segments(string path)
    {
        if (path == "/")
            return [];

        var segments = path[1..(path.EndsWith('/') ? ^1 : ^0)].Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var raw = segments[i];
            var decoded = Uri.UnescapeDataString(raw);
            if (Regex.IsMatch(decoded, "%[0-9A-Fa-f]{2}") || decoded.Contains('\\') || decoded.Contains('\uFFFD') || decoded.Any(char.IsControl) ||
                decoded is "." or ".." || decoded.Length > 2048)
                throw ResponseContractException.Unsupported("Ambiguous path encoding or oversized path segment.");

            segments[i] = decoded;
        }

        return segments;
    }

    sealed class Route
    {
        internal string Path { get; }
        internal JsonElement Item { get; }
        internal string[] Shape { get; }
        internal string Precedence { get; }
        internal Dictionary<int, Regex?> Parameters { get; } = [];

        internal Route(string path, JsonElement item)
        {
            Path = path;
            Item = item;
            Shape = Segments(path);
            var raw = path.Split('/');
            var ranks = new char[Shape.Length];
            for (var i = 0; i < Shape.Length; i++)
            {
                // Encoded braces are literals. Recognize placeholders before decoding the path.
                var part = raw[i + 1];
                var shape = Regex.Replace(part, @"\{[^{}]+\}", "\u0001");
                if (shape.Contains('{') || shape.Contains('}') || shape.Contains("\u0001\u0001"))
                    throw ResponseContractException.Unsupported("Invalid OpenAPI path template.");

                if (shape == part)
                    continue;

                shape = Uri.UnescapeDataString(shape);
                Shape[i] = shape;
                if (shape.Length == 1)
                {
                    ranks[i] = '2';
                    Parameters.Add(i, null);

                    continue;
                }

                ranks[i] = '1';
                var expression = string.Join(".+", shape.Split('\u0001').Select(Regex.Escape));
                Parameters.Add(i, new(@"\A" + expression + @"\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
            }

            Precedence = new(ranks);
        }

        internal bool Matches(ReadOnlySpan<string> parts)
        {
            if (parts.Length != Shape.Length)
                return false;

            for (var i = 0; i < parts.Length; i++)
            {
                if (Parameters.TryGetValue(i, out var pattern)
                        ? parts[i].Length == 0 || pattern?.IsMatch(parts[i]) == false
                        : !Shape[i].Equals(parts[i], StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }
    }
}