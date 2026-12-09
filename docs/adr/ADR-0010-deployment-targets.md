# ADR-0010 — Deployment: Docker Compose locally; Azure Container Apps via Bicep

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Developer machine is Windows with Docker Desktop; target cloud is Azure; Kubernetes would not strengthen the story.

## Decision
Compose for local and CI E2E; Bicep for Azure Container Apps, PostgreSQL Flexible Server, Key Vault, ACR, Log Analytics. Azure IaC is AUTHORED until deployed and evidenced.

## Consequences
Quick to run; cloud claims limited to what is verified.

## Revisit when
A customer mandates AKS or another platform.
