# Authentication configuration

The Development API exposes `POST /auth/login` with `{ "email", "password", "tenantSlug" }`. It returns a short-lived bearer token. `GET /auth/me` requires that token. Login errors share one `401` response, and the login endpoint is limited to five attempts per minute per remote IP.

Development mode generates a random signing key when `Auth:Jwt:SigningKey` is absent. The key exists only for that process, so restarting the API invalidates existing tokens. To keep a key across local restarts, supply `Auth__Jwt__SigningKey` through the environment or user-secrets. Use at least 32 UTF-8 bytes. Never commit a real signing key.

For an Entra ID/OIDC deployment, set `Auth__Oidc__Authority` to the tenant's HTTPS authority and `Auth__Jwt__Audience` to the API audience. The JWT bearer handler obtains signing keys and issuer metadata from that authority. `Auth__Oidc__ClientId` records the configured client identifier for the future interactive client; API token validation uses the audience. The local password login and local token issuer are disabled when an OIDC authority is configured. Entra access tokens must carry a GUID `tid`, a subject/name identifier, and a role claim. The Development issuer assigns `tid` from the authenticated user's stored tenant after password verification.

The username/password endpoint is a demo-only flow. Production web clients should use OIDC authorization code with PKCE and a backend-for-frontend or secure HTTP-only cookie design instead of collecting user passwords.

The authentication store is the only code allowed to bypass the EF user filter: it first resolves the tenant by its public slug, then constrains credential lookup to that tenant's database ID. All authenticated request data access continues to use `tid` from the validated token.
