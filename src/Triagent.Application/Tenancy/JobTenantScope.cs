namespace Triagent.Application.Tenancy;

public sealed class JobTenantScope : IJobTenantScope
{
    private readonly AsyncLocal<Guid?> _current = new();

    public Guid? TenantId => _current.Value;

    public IDisposable Begin(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A job tenant id is required.", nameof(tenantId));
        var prior = _current.Value;
        _current.Value = tenantId;
        return new RestoreScope(_current, prior);
    }

    private sealed class RestoreScope(AsyncLocal<Guid?> current, Guid? prior) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            current.Value = prior;
            _disposed = true;
        }
    }
}
