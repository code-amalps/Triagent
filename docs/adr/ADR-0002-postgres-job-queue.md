# ADR-0002 — Postgres-backed job queue; no RabbitMQ or Redis in v1

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
The plan needs durable async jobs, retries, dead-letter and replay. Extra infrastructure adds setup cost on Windows and failure modes without proving more.

## Decision
Implement IJobQueue on PostgreSQL using FOR UPDATE SKIP LOCKED with lock expiry, heartbeat, exponential backoff and dead-letter. No Redis; caching is not needed in v1.

## Consequences
Fewer moving parts; transactional enqueue with business data. Throughput ceiling is lower than a broker.

## Revisit when
Sustained queue depth or latency shows Postgres polling is the bottleneck, or an Azure Service Bus adapter is needed for a customer environment.
