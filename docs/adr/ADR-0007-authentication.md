# ADR-0007 — Authentication: local dev JWT issuer, OIDC-ready

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Runnable demo needs login without an external IdP; production needs enterprise SSO.

## Decision
Built-in dev JWT issuer with seeded users in Development/demo mode. JWT validation is configurable for OIDC (Entra ID). Demo SPA keeps the token in sessionStorage, documented as a limitation.

## Consequences
Zero external dependencies for demo; SSO verified only by configuration tests until a tenant is available.

## Revisit when
A real IdP is available for verification; move SPA to code+PKCE or a BFF.
