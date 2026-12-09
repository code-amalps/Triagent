using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Authentication.Allowlisted;

public sealed class AuthenticationUserStore(TriagentDbContext db, IPasswordHasher<User> passwordHasher, string dummyPasswordHash)
{
    public async Task<AuthenticatedUser?> AuthenticateAsync(string tenantSlug, string email, string password, CancellationToken cancellationToken)
    {
        if (tenantSlug.Length is 0 or > 63 || email.Length is 0 or > 256 || password.Length is 0 or > 1024) return null;
        if (!System.Text.RegularExpressions.Regex.IsMatch(tenantSlug, "^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return null;

        var normalizedEmail = email.Trim().ToUpperInvariant();
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == tenantSlug, cancellationToken);
        // This narrowly scoped authentication lookup is allowlisted: tenant is resolved from the requested slug first, then user lookup is constrained to that database tenant id.
        var user = tenant is null
            ? null
            : await db.Users.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.Email.ToUpper() == normalizedEmail, cancellationToken);

        var hash = user?.PasswordHash ?? dummyPasswordHash;
        var verification = passwordHasher.VerifyHashedPassword(user ?? new User(), hash, password);
        if (user is null || !user.IsActive || verification == PasswordVerificationResult.Failed) return null;

        return new AuthenticatedUser(tenant!.Id, user.Id, user.Email, user.DisplayName, user.Role);
    }
}

public sealed record AuthenticatedUser(Guid TenantId, Guid UserId, string Email, string DisplayName, string Role);
