namespace Triagent.Application.Tenancy;

public interface ITenantContext
{
    Guid? TenantId { get; }
}

public interface ITenantOwned
{
    Guid TenantId { get; set; }
}

public interface IJobTenantScope
{
    IDisposable Begin(Guid tenantId);
    Guid? TenantId { get; }
}
