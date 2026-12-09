# Security policy

Triagent is an in-progress, synthetic-data project. It is not a certified or production-ready service. Do not submit real customer, employer, client, or personal information in issues or test fixtures.

## Reporting a vulnerability

Do not publish secrets, exploit details, or personal data in a public issue. Contact the repository owner through a private channel and include the affected commit, impact, and a minimal synthetic reproduction. The repository has no dedicated security response SLA yet.

## Current controls and limitations

- All connector writes must pass through the safety gateway; sensitive writes require approval.
- Tenant identity must come from the authenticated token, never from request input.
- Credentials and tokens must not appear in logs, responses, or committed files.
- Prompt and ticket content is untrusted input. LLM output cannot authorize a tool call.
- Demo authentication, tenant isolation, Docker deployment, and the security gates are not verified yet. See [`STATUS.md`](STATUS.md) and the [threat model](docs/07-SECURITY-THREAT-MODEL.md).
