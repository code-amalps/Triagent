using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Triagent.Application.Tenancy;

namespace Triagent.Infrastructure.Persistence;

public sealed class TenantSaveChangesInterceptor(ITenantContext tenantContext) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context) PrepareTenantChanges(context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) PrepareTenantChanges(context);
        return ValueTask.FromResult(result);
    }

    public void PrepareTenantChanges(DbContext context)
    {
        var entries = context.ChangeTracker.Entries<ITenantOwned>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (entries.Length == 0) return;

        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("A tenant scope is required to write tenant-owned data.");

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.TenantId == Guid.Empty) entry.Entity.TenantId = tenantId;
                else if (entry.Entity.TenantId != tenantId) throw new InvalidOperationException("The entity tenant does not match the current tenant scope.");
                continue;
            }

            if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                var originalTenantId = (Guid)entry.Property(nameof(ITenantOwned.TenantId)).OriginalValue!;
                if (originalTenantId != tenantId || entry.Entity.TenantId != originalTenantId)
                    throw new InvalidOperationException("Tenant-owned data cannot be changed outside its original tenant scope.");
            }
        }
    }
}
