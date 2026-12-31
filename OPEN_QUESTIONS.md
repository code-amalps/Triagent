# Open Questions and Parking Lot

Each question has a **default assumption** so work never stops. Resolve by editing the row and noting the date.

| ID | Question | Default assumption | Owner | Status |
|---|---|---|---|---|
| OQ-001 | Does the owner's LLM gateway expose an OpenAI-compatible `/v1/chat/completions` API and honour the `X-Triagent-*` headers (`docs/12`)? | Yes for the API; headers optional. Triagent works without the gateway | Owner | Open |
| OQ-002 | Which real LLM endpoint/model/key will be used for the real-model eval (G4b)? | None available to the build agent; G4b stays `AUTHORED` | Owner | Open |
| OQ-003 | Is an Azure subscription available to verify the IaC and deployment guide? | No; Azure items stay `AUTHORED` | Owner | Open |
| OQ-004 | GitHub remote availability in the current checkout | Resolved 2026-12-31: `origin` is `https://github.com/code-amalps/Triagent.git` with active/default branch `development`; after owner-approved force-push replaced unrelated TokenGate history, `58b968c` is pushed and hosted CI run 52910972728 passed all four jobs | Owner | Resolved |
| OQ-005 | Who will be the 1–3 pilot users (`docs/14`)? | Pilot is optional; skip if none | Owner | Open |
| OQ-006 | Is EU data residency required for the (simulated) customer? | Preferred, not mandatory; provider/region is configuration | Owner | Open |
| OQ-007 | Project licence — MIT acceptable? | MIT (ADR-0012) | Owner | Open |

## Parking lot (out of scope for v1)

DocuFlow-style document ingestion; visual workflow designer; pgvector retrieval; Service Bus adapter; RLS in PostgreSQL; additional channels (chat/voice); automatic compensation for partial failures; multi-language UI.
