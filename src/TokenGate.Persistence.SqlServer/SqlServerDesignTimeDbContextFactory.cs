using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TokenGate.Persistence.SqlServer;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> to generate the SQL Server migration set. The
/// runtime never uses the design-time connection string; it is deliberately LocalDB so that
/// developers do not need a server to add a migration.
/// </summary>
public sealed class SqlServerDesignTimeDbContextFactory : IDesignTimeDbContextFactory<TokenGateDbContext>
{
    public TokenGateDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TokenGateDbContext>()
            .UseSqlServer(
                "Server=(localdb)\\MSSQLLocalDB;Database=TokenGateDesign;Trusted_Connection=True;TrustServerCertificate=True",
                sql => sql.MigrationsAssembly(typeof(SqlServerDesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;

        return new TokenGateDbContext(options);
    }
}
