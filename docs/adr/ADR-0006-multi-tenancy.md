# ADR-0006 — Multi-tenancy via shared schema, tenant_id and EF global filters

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Need tenant isolation with minimal complexity.

## Decision
Shared schema; tenant_id on every tenant table; EF global query filters; SaveChanges interceptor; tenant from JWT only; IgnoreQueryFilters restricted by architecture test. PostgreSQL row-level security is deferred.

## Consequences
Simple and testable; correctness depends on the application layer (mitigated by the SEC-001 enumeration test).

## Revisit when
A customer requires database-enforced isolation; add RLS or schema-per-tenant.
