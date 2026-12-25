using System.Text;

namespace FastEndpoints.Testing;

/// <summary>The stage at which a response failed validation.</summary>
public enum ResponseContractFailure
{
    /// <summary>The fixture or document could not be prepared.</summary>
    Setup,
    /// <summary>No unique path and method matched.</summary>
    UnmatchedOperation,
    /// <summary>No response covered the HTTP status.</summary>
    UndocumentedStatus,
    /// <summary>The response media type did not match.</summary>
    MediaMismatch,
    /// <summary>The body was missing, unexpected or invalid JSON.</summary>
    BodyMismatch,
    /// <summary>The JSON value violated the selected schema.</summary>
    SchemaViolation,
    /// <summary>The contract or representation cannot be checked.</summary>
    UnsupportedContract,
    /// <summary>A size, complexity or read limit was exceeded.</summary>
    LimitExceeded
}

/// <summary>A redacted failure at an instance JSON Pointer. An empty pointer denotes the root.</summary>
public sealed record ResponseContractViolation(string Pointer, string Keyword, string Detail);

/// <summary>A failed response check or fixture setup. Transport failures and caller cancellation propagate separately.</summary>
public sealed class ResponseContractException : Exception
{
    /// <summary>The category of the failure.</summary>
    public ResponseContractFailure Failure { get; }

    /// <summary>Up to ten redacted schema violations, ordered by pointer and keyword.</summary>
    public IReadOnlyList<ResponseContractViolation> Violations { get; }

    readonly string _reason;
    readonly bool _truncated;

    internal ResponseContractException WithContext(string context)
        => new(Failure, _reason, context, Violations.Count == 0 ? null : Violations.ToList(), _truncated);

    internal ResponseContractException(ResponseContractFailure failure, string reason, string context = "", List<ResponseContractViolation>? errors = null, bool truncated = false)
        : base(Format(reason, context, errors, truncated))
    {
        Failure = failure;
        _reason = reason;
        _truncated = truncated;
        Violations = errors is null ? [] : errors.AsReadOnly();
    }

    static string Format(string reason, string context, List<ResponseContractViolation>? errors, bool truncated)
    {
        var message = new StringBuilder(reason);
        if (context.Length > 0)
            message.AppendLine().Append(context);

        if (errors is not null)
        {
            foreach (var error in errors)
                message.AppendLine().Append(error.Pointer).Append("   ").Append(error.Keyword).Append("   ").Append(error.Detail);
        }

        var text = message.ToString();
        if (Encoding.UTF8.GetByteCount(text) > 4070)
        {
            Span<byte> bytes = stackalloc byte[4070];
            Encoding.UTF8.GetEncoder().Convert(text, bytes, true, out _, out var written, out _);
            text = Encoding.UTF8.GetString(bytes[..written]);
            truncated = true;
        }

        return truncated ? text + "\n[truncated]" : text;
    }

    internal static string Safe(string value)
        => value.Length > 256 || value.Any(char.IsControl) ? "[redacted]" : value;

    internal static ResponseContractException Unsupported(string reason)
        => new(ResponseContractFailure.UnsupportedContract, reason);

    internal static ResponseContractException Limit()
        => new(ResponseContractFailure.LimitExceeded, "Response contract size or complexity limit exceeded.");
}