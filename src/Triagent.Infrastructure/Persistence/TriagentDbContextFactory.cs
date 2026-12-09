using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Triagent.Infrastructure.Persistence;

public sealed class TriagentDbContextFactory : IDesignTimeDbContextFactory<TriagentDbContext>
{
    public TriagentDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Triagent")
            ?? "Host=localhost;Port=5433;Database=triagent;Username=triagent;Password=triagent_dev_only";
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(connectionString).Options;
        return new TriagentDbContext(options);
    }
}
