using System.Security.Claims;
using Triagent.Application.Tenancy;

namespace Triagent.Api.Tenancy;

public sealed class HttpTenantContext(IHttpContextAccessor httpContextAccessor, IJobTenantScope jobTenantScope) : ITenantContext
{
    public Guid? TenantId
    {
        get
        {
            var httpContext = httpContextAccessor.HttpContext;
            if (httpContext is null) return jobTenantScope.TenantId;

            // Webhook intake authenticates the request by HMAC signature rather than a user token, so it
            // opens an explicit request scope after verifying the signature against the tenant secret.
            var requestTenantId = RequestTenantScope.Current(httpContext);
            if (requestTenantId.HasValue) return requestTenantId;

            var user = httpContext.User;
            if (user is not null)
            {
                var tenantClaim = user.FindFirstValue("tid");
                return Guid.TryParse(tenantClaim, out var tenantId) && tenantId != Guid.Empty ? tenantId : null;
            }

            return jobTenantScope.TenantId;
        }
    }
}

/// <summary>
/// Narrow per-request tenant scope for anonymous requests whose tenant is proven by a verifiable signature,
/// such as the HMAC-signed ticket webhook. It is stored on HttpContext.Items, requires an explicit non-empty
/// tenant id, restores any prior value on dispose, and is never derived from request bodies or headers.
/// </summary>
public static class RequestTenantScope
{
    private const string ItemKey = "Triagent.RequestTenantScope";

    public static IDisposable Begin(HttpContext context, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (tenantId == Guid.Empty) throw new ArgumentException("A request tenant id is required.", nameof(tenantId));
        var hadPrior = context.Items.TryGetValue(ItemKey, out var prior);
        context.Items[ItemKey] = tenantId;
        return new Restore(context, hadPrior, prior);
    }

    internal static Guid? Current(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var value) && value is Guid tenantId && tenantId != Guid.Empty
            ? tenantId
            : null;

    private sealed class Restore(HttpContext context, bool hadPrior, object? prior) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            if (hadPrior) context.Items[ItemKey] = prior;
            else context.Items.Remove(ItemKey);
            _disposed = true;
        }
    }
}
