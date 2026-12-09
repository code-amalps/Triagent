# ADR-0011 — Realtime updates with SignalR

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Execution timeline and approvals benefit from live updates; owner has SignalR experience.

## Decision
SignalR hub with per-tenant groups; server events ExecutionUpdated and ApprovalRequested; UI falls back to polling.

## Consequences
Good UX; needs sticky sessions or a backplane when scaled out.

## Revisit when
More than one API replica is deployed; add Azure SignalR or a backplane.
