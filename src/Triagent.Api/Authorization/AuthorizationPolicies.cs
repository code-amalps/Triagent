using Microsoft.AspNetCore.Authorization;

namespace Triagent.Api.Authorization;

public static class AuthorizationPolicies
{
    public const string Viewer = "Viewer";
    public const string Operator = "Operator";
    public const string Approver = "Approver";
    public const string Admin = "Admin";

    public static IServiceCollection AddTriagentAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = options.DefaultPolicy;
            options.AddPolicy(Viewer, policy => policy.RequireRole("Viewer", "Operator", "Approver", "Admin"));
            options.AddPolicy(Operator, policy => policy.RequireRole("Operator", "Approver", "Admin"));
            options.AddPolicy(Approver, policy => policy.RequireRole("Approver", "Admin"));
            options.AddPolicy(Admin, policy => policy.RequireRole("Admin"));
        });
        return services;
    }
}
