# Azure demo deployment

`main.bicep` deploys a single-region demo of TokenGate:

- Azure Container Apps environment with two apps (API and Angular dashboard)
- Azure SQL Database (serverless, auto-pause)
- Azure Cache for Redis (Basic by default)
- Key Vault with the connection strings, bootstrap keys and user-hash secret
- Log Analytics workspace and Application Insights
- User-assigned managed identity with `Key Vault Secrets User`

## Prerequisites

- Azure CLI (`az`) and a signed-in subscription with permission to create role assignments.
- Bicep is bundled with the CLI (`az bicep install` if prompted).
- Container images reachable from Azure. The defaults point at
  `ghcr.io/code-amalps/tokengate-api:latest` and `.../tokengate-ui:latest`; pass `-ImageApi` and
  `-ImageUi` to override with a pinned release tag such as `:1.0.0` or an immutable digest.
  Release tags publish multi-arch images to GHCR (see `docs/operations/2026-12-14-p10d-release.md`).
- An OpenAI-compatible key if you want real models. Without it the demo keeps the mock
  deployments from `appsettings.json` and still exercises every gateway feature.

## Validate without Azure credentials

```powershell
./deploy/azure/deploy.ps1 -DryRun
```

The script runs `az bicep build` and prints the planned resource group, images and region without
calling Azure. `az bicep build --file deploy/azure/main.bicep` also works on its own.

## GitHub Actions what-if (read-only, no deployment)

`.github/workflows/azure-whatif.yml` is manually triggered and runs `az bicep build` plus
`az deployment group what-if` only when both `AZURE_CREDENTIALS` and `AZURE_SUBSCRIPTION_ID`
repository secrets are configured. Without those secrets it exits with a clear skipped message.
It never deploys resources and only targets an existing resource group; if the group does not
exist it records that and exits. This workflow was added in P13 but not executed in the
development environment (no `gh`/Azure credentials), so the template remains template-validated
only.

## Deploy

```powershell
$env:TOKENGATE_SQL_PASSWORD = '<long random password>'
$env:OPENAI_API_KEY = 'sk-...'          # optional
./deploy/azure/deploy.ps1 -ResourceGroup tokengate-demo -Location swedencentral -AlertEmail ops@example.com
```

Pass `-AlertEmail` to route the four SLO alerts by email; without it they remain in the portal.
`-NoAlerts` creates the rules disabled for a short-lived demo. The thresholds and queries are in
[docs/SLO.md](../../docs/SLO.md).

The script generates bootstrap tenant/admin keys when `TOKENGATE_TENANT_KEY` /
`TOKENGATE_ADMIN_KEY` are absent and writes them, together with the endpoints, to
`deploy/azure/.last-deployment.json` (gitignored). Treat that file as a secret.

## Smoke test

```powershell
$api = (Get-Content deploy/azure/.last-deployment.json | ConvertFrom-Json).apiUrl
Invoke-RestMethod "$api/healthz"
Invoke-RestMethod "$api/readyz"
$body = @{ model = 'tg-auto'; messages = @(@{ role = 'user'; content = 'hello' }) } | ConvertTo-Json
Invoke-RestMethod "$api/v1/chat/completions" -Method Post `
  -Headers @{ Authorization = 'Bearer <tenant key>' } `
  -ContentType 'application/json' -Body $body
```

Open the dashboard URL and sign in with the admin key. The dashboard talks to the API through
the same Container Apps environment; `API_HOST` is set to the API app name.

## Cost and teardown

The demo is intentionally small but not free. Expect a few US dollars per day when idle:
Container Apps consumption, SQL serverless (auto-pauses after 60 minutes), Basic Redis, Key
Vault operations and Log Analytics ingestion. Delete everything with:

```powershell
az group delete --name tokengate-demo --yes --no-wait
```

## What this template does not do

- No private networking, private endpoints or VNet integration.
- No custom domains or managed certificates; Container Apps supplies the HTTPS endpoint.
- The four alert rules are created, but no deployment in this repository has fired them against
  real traffic. Treat the thresholds as reviewed defaults, not tuned production values.
- No CI/CD identity federation; the deploy script uses your signed-in CLI session.
- No multi-region or zone redundancy.
- Secrets passed as deployment parameters appear in Azure deployment history. For production,
  create the Key Vault secrets out of band and reference them, or deploy through a pipeline with
  short-lived OIDC credentials and a private parameter store.
- The Basic Redis tier does not provide the RediSearch module, so the semantic cache falls back
  to the in-process index on each replica. Use Azure Managed Redis with the search module (or a
  self-hosted Redis Stack) if shared semantic reuse matters.
