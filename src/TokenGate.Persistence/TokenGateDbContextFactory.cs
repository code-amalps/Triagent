using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TokenGate.Persistence;

/// <summary>Design-time factory so <c>dotnet ef</c> can build migrations without the API host.</summary>
public sealed class TokenGateDbContextFactory : IDesignTimeDbContextFactory<TokenGateDbContext>
{
    public TokenGateDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TokenGateDbContext>()
            .UseSqlite("Data Source=tokengate-design.db")
            .Options;

        return new TokenGateDbContext(options);
    }
}
