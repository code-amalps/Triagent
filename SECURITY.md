# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 1.x | Yes |
| 0.x | No (development snapshots) |

Only the latest 1.x patch receives security fixes. Upgrade to the newest patch before reporting a
problem that may already be fixed.

## Reporting a vulnerability

Please **do not open a public issue** for a suspected vulnerability.

Use GitHub's private vulnerability reporting: open the repository's **Security** tab and choose
**Report a vulnerability**. If that is unavailable, contact the repository owner privately
through the contact method on their GitHub profile. Do not send secrets, live keys or customer
prompts in the first message; describe the impact and a minimal reproduction instead.

Include:

- the affected version (`/healthz` or the dashboard footer) and deployment (Docker, Helm, Azure,
  local);
- a description of the issue and who can exploit it;
- reproduction steps or a proof of concept with test data only;
- any suggested fix or mitigation.

We aim to acknowledge a report within five business days and to agree a disclosure timeline with
the reporter. Please give us a reasonable window to ship a fix before publishing details.

## Scope

In scope:

- authentication and authorisation bypass, including tenant or role escalation;
- exposure of gateway keys, admin keys, provider credentials, the user-hash secret or logged
  payloads;
- cache isolation failures that return another tenant's response;
- denial of service caused by a gateway bug (not by the upstream provider);
- SQL injection, unsafe deserialisation, path traversal and similar input-handling flaws;
- supply-chain issues in the Dockerfiles, Helm chart, Bicep template or CI workflows.

Out of scope for this policy:

- provider-side vulnerabilities and model behaviour;
- misconfiguration of a deployment (public admin keys, open ingress without TLS, default
  passwords left in place);
- the documented demo simplifications in [docs/LIMITATIONS.md](docs/LIMITATIONS.md);
- rate limiting being per-process, which is documented;
- findings that require a compromised host or an attacker with database/Key Vault access.

## Security documentation

The threat model, implemented controls, residual risks and the deployment checklist are in
[docs/SECURITY.md](docs/SECURITY.md). The redaction rules are in
[docs/REDACTION.md](docs/REDACTION.md). Operational procedures (key rotation, backup/restore) are
in [docs/RUNBOOK.md](docs/RUNBOOK.md).

## Safe harbour

We will not pursue legal action against researchers who:

- make a good-faith effort to avoid privacy violations, data destruction and service disruption;
- use only test data and the minimum access needed to demonstrate the issue;
- report privately and give us a reasonable time to fix the issue before disclosure.

This policy does not authorize testing against third-party systems or data you do not own.
