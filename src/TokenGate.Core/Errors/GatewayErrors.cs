namespace TokenGate.Core.Errors;

/// <summary>The OpenAI-compatible error envelope returned by every public endpoint.</summary>
public sealed record OpenAiErrorEnvelope(OpenAiError Error)
{
    public static OpenAiErrorEnvelope Create(string message, string type, string? code = null, string? param = null) =>
        new(new OpenAiError(message, type, param, code));
}

/// <summary>The error body inside <see cref="OpenAiErrorEnvelope"/>.</summary>
public sealed record OpenAiError(string Message, string Type, string? Param = null, string? Code = null);

/// <summary>An exception that maps directly to an OpenAI-format HTTP error.</summary>
public class GatewayException : Exception
{
    public GatewayException(string message, int statusCode, string type, string? code = null, string? param = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        Type = type;
        Code = code;
        Param = param;
    }

    public int StatusCode { get; }

    public string Type { get; }

    public string? Code { get; }

    public string? Param { get; }

    public OpenAiErrorEnvelope ToEnvelope() => new(new OpenAiError(Message, Type, Param, Code));

    public static GatewayException Unauthorized(string message = "Invalid or missing API key.") =>
        new(message, 401, "authentication_error", "invalid_api_key");

    public static GatewayException Forbidden(string message = "This API key is not allowed to perform that action.") =>
        new(message, 403, "permission_error", "insufficient_permissions");

    public static GatewayException InvalidRequest(string message, string? param = null, string? code = "invalid_request") =>
        new(message, 400, "invalid_request_error", code, param);

    public static GatewayException ModelNotFound(string model) =>
        new($"The model '{model}' does not exist or you do not have access to it.", 404, "invalid_request_error", "model_not_found", "model");

    public static GatewayException BudgetExceeded(string message = "Budget limit exceeded.") =>
        new(message, 429, "rate_limit_error", "budget_exceeded");

    public static GatewayException ProviderUnavailable(string message = "No provider could serve the request.") =>
        new(message, 502, "server_error", "provider_unavailable");
}

/// <summary>An error returned by an upstream provider.</summary>
public sealed class ProviderException : Exception
{
    public ProviderException(string message, int statusCode, string? code = null, bool transient = false, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        Code = code;
        IsTransient = transient || statusCode is 408 or 429 or >= 500;
    }

    public int StatusCode { get; }

    public string? Code { get; }

    public bool IsTransient { get; }
}
