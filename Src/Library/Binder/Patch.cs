using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace FastEndpoints;

/// <summary>
/// A JSON request field that distinguishes an omitted property from a supplied value, including null.
/// </summary>
public readonly struct Patch<T> : IPatch
{
    /// <summary>Whether the client supplied this field.</summary>
    public bool IsSet { get; }

    /// <summary>The supplied value, or the default value of <typeparamref name="T"/> if omitted.</summary>
    public T Value { get; }

    /// <summary>Creates a supplied field, even when the value is null or default.</summary>
    public Patch(T value)
    {
        Value = value;
        IsSet = true;
    }

    /// <summary>Applies the action only when the client supplied this field.</summary>
    public void IfSet(Action<T> action)
    {
        if (IsSet)
            action(Value);
    }

    /// <summary>Returns the existing value only when the client omitted this field.</summary>
    public T OrElse(T existingValue)
        => IsSet ? Value : existingValue;

    /// <summary>Assigns a supplied value to a patch field.</summary>
    public static implicit operator Patch<T>(T value)
        => new(value);

    JsonTypeInfo IPatch.CreateTypeInfo(JsonSerializerOptions options)
        => JsonMetadataServices.CreateValueInfo<Patch<T>>(options, new Converter());

    sealed class Converter : JsonConverter<Patch<T>>
    {
        public override Patch<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            try
            {
                return new(JsonSerializer.Deserialize(ref reader, (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T)))!);
            }
            catch (JsonException ex)
            {
                // Let the outer serializer attach the request property's path.
                throw new PatchJsonException(ex);
            }
        }

        public override void Write(Utf8JsonWriter writer, Patch<T> value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value.Value, (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T)));
    }
}

interface IPatch
{
    bool IsSet { get; }
    JsonTypeInfo CreateTypeInfo(JsonSerializerOptions options);
}

static class PatchExtensions
{
    internal static bool IsPatch(this Type type)
        => typeof(IPatch).IsAssignableFrom(type);
}

sealed class PatchJsonException(JsonException inner) : JsonException(inner.Message, inner)
{
    public JsonException WithFullPath()
    {
        // Each Deserialize call starts its own path at $ relative to the patch property.
        var path = Path;
        JsonException error = this;

        while (error is PatchJsonException { InnerException: JsonException cause })
        {
            if (cause.Path is { Length: > 1 } child && child[0] == '$')
                path += child[1..];

            error = cause;
        }

        return path == Path ? this : new JsonException(error.Message, path, error.LineNumber, error.BytePositionInLine, error.InnerException);
    }
}

// A converter attribute hides Value from source generation. An options-wide converter disables fast-path writes for unrelated DTOs.
sealed class PatchTypeInfoResolver : IJsonTypeInfoResolver
{
    internal static readonly PatchTypeInfoResolver Instance = new();

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Patch<T> is a struct with no parameterless constructor to preserve.")]
    public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
    {
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Patch<>))
            return null;

        return HasCustomConverter(type, options) ? null : ((IPatch)Activator.CreateInstance(type)!).CreateTypeInfo(options);
    }

    internal static bool HasCustomConverter(Type type, JsonSerializerOptions options)
    {
        foreach (var converter in options.Converters)
        {
            if (converter.CanConvert(type))
                return true;
        }

        return false;
    }
}