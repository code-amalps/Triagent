using System.Security.Claims;
using Triagent.Application.Tenancy;

namespace Triagent.Api.Tenancy;

public sealed class HttpTenantContext(IHttpContextAccessor httpContextAccessor, IJobTenantScope jobTenantScope) : ITenantContext
{
    public Guid? TenantId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user is not null)
            {
                var tenantClaim = user.FindFirstValue("tid");
                return Guid.TryParse(tenantClaim, out var tenantId) && tenantId != Guid.Empty ? tenantId : null;
            }

            return jobTenantScope.TenantId;
        }
    }
}
