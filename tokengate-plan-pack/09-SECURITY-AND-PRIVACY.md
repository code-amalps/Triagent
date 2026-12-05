# 09 - Security and Privacy

## Threat model (short)
| Threat | Mitigation |
|---|---|
| Cross-tenant cache leakage | Tenant id in cache key and Redis prefix; test per release |
| Stolen gateway key | Hashed at rest, shown once, revocation, per-key budgets and rate limits |
| Provider keys exposed | Only in env or Key Vault; never in DB or logs; never echoed in errors |
| Sensitive data in logs | Redaction before storage, logging opt-out per key, retention job, no prompt bodies in app logs |
| Prompt injection via cached content | Cache stores model output only for the same tenant and same system prompt hash; semantic cache never crosses system prompt or tool set |
| Budget bypass | Server-side accumulation; header spoofing cannot change tenant; admin routes need admin key |
| SSRF via configurable provider URLs | Allowlist of provider hosts in config; only admin can change; validate on save |
| DoS | Request size limit, rate limit per key, timeouts, bounded channel with drop counter |
| Poisoned cache | Cache purge endpoint; `x-tg-cache: refresh`; TTL; do not cache non-200, content-filtered, or truncated outputs |
| Judge manipulation | Judge sees data as quoted content with instructions to ignore embedded directives; strict JSON schema |

## Privacy
- Default for new keys: logging **on** in dev, **off** in production templates. Document the trade-off.
- `UserHash` = HMAC-SHA256 with a server-side secret; raw user ids never stored.
- Redaction is best-effort; document known gaps. Never claim it guarantees PII removal.
- Retention default 30 days for payloads; metrics rows kept longer.

## Checklist (tick before v1.0.0)
- [ ] Secrets only via env/Key Vault; `.env` in `.gitignore`; secret scanning on
- [ ] Cross-tenant cache test passing
- [ ] Redaction corpus results documented
- [ ] Rate limiting and size limits enabled by default
- [ ] Admin endpoints require admin key; tested
- [ ] Provider host allowlist enforced
- [ ] Dependency vulnerabilities clean
- [ ] Security notes and limitations section in README
- [ ] Container runs as non-root, read-only filesystem where possible
