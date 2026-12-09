# ADR-0008 — Knowledge retrieval with PostgreSQL full-text search

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
KB is small and keyword-rich; a vector store adds infrastructure and embedding costs.

## Decision
tsvector column with weighted fields and GIN index; top-k by ts_rank. No embeddings in v1.

## Consequences
No extra dependency; recall limited for paraphrased queries.

## Revisit when
Eval shows retrieval is the main error source; add pgvector behind the same interface.
