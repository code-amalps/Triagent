# Configuration reference

Configuration is read from `appsettings.json`, environment variables and command-line
arguments in the standard ASP.NET Core order. Environment variables use `__` between sections,
for example `Cache__SemanticThreshold=0.95` or `Providers__OpenAICompat__ApiKey=...`.

The values below are the shipped defaults in `src/TokenGate.Api/appsettings.json`. They are
development defaults, not production recommendations.

## Host and limits

| Key | Default | Meaning |
|---|---|---|
| `ASPNETCORE_URLS` | `http://localhost:5080` (launch profile) | Listen addresses. Containers use `http://+:8080`. |
| `Limits:MaxRequestBodyBytes` | `1000000` | Request body ceiling for `/v1`. Oversized requests return `413` with `code: request_too_large`. |
| `Limits:RequestTimeoutSeconds` | `120` | End-to-end timeout. Timed-out requests return `504` with `code: request_timeout`. |
| `Limits:ShutdownTimeoutSeconds` | `30` | Grace period for in-flight work and the metering drain on shutdown. |
| `RateLimit:Enabled` | `true` | Per-key token bucket on `/v1`. Health, docs and admin routes are not throttled by this limiter. |
| `RateLimit:RequestsPerMinute` | `600` | Steady refill rate per gateway key. |
| `RateLimit:Burst` | `120` | Bucket capacity and therefore the allowed burst. |
| `AllowedHosts` | `*` | ASP.NET Core host filtering, unrelated to provider SSRF policy. |

Rejected rate-limit requests include `x-ratelimit-limit-requests`,
`x-ratelimit-remaining-requests`, `x-ratelimit-reset-requests` and `Retry-After`.

## Database

| Key | Default | Meaning |
|---|---|---|
| `Database:Provider` | `Sqlite` | `Sqlite` or `SqlServer`. |
| `Database:ConnectionString` | `Data Source=App_Data/tokengate.db` | Provider-specific connection string. |
| `Database:AutoMigrate` | `true` | Migrate SQLite on startup; SQL Server runs `EnsureCreated` unless migrations are applied separately. |
| `Database:WriterBatchSize` | `200` | Rows per telemetry batch. |
| `Database:WriterQueueCapacity` | `10000` | Bounded channel capacity. Full queues drop records and increment `Dropped`. |

For containers, point `Database:ConnectionString` at a mounted volume or SQL Server. The
shipped compose file uses SQLite on a named volume.

## Redis and cache

| Key | Default | Meaning |
|---|---|---|
| `Redis:Enabled` | `false` | Use Redis for exact cache, semantic index and spend counters. |
| `Redis:ConnectionString` | empty | StackExchange.Redis connection string. Cache failures fail open. |
| `Cache:Enabled` | `true` | Master switch for both caches. |
| `Cache:Provider` | `Memory` | `Memory` or `Redis`. |
| `Cache:MaxTemperature` | `0.2` | Requests above this temperature bypass the exact cache. |
| `Cache:TtlHours` | `24` | Exact-cache TTL. |
| `Cache:OperationTimeoutMs` | `250` | Per-operation cache timeout before failing open. |
| `Cache:MemoryMaxEntries` | `10000` | Memory exact-cache bound. |
| `Cache:SemanticEnabled` | `true` | Enable semantic reuse. |
| `Cache:SemanticThreshold` | `0.93` | Default cosine-similarity threshold. |
| `Cache:SemanticThresholds` | per deployment | Route-specific thresholds, e.g. `mock-large: 0.95`. |
| `Cache:SemanticMaxTurns` | `10` | Longer conversations skip semantic caching. |
| `Cache:SemanticTtlHours` | `24` | Semantic entry TTL. |
| `Cache:SemanticMaxEntries` | `10000` | In-memory semantic index bound. |
| `Cache:SemanticExcludeTools` | `true` | Do not reuse across tool sets. |
| `Cache:SemanticExcludeResponseFormat` | `true` | Do not reuse across structured-output shapes. |
| `Cache:SemanticNumericGuard` | `true` | Skip reuse when numeric entities differ. |
| `Cache:SemanticTimeoutMs` | `1000` | Semantic lookup timeout. |
| `Cache:CacheableFinishReasons` | `stop`, `tool_calls` | Answers with other finish reasons are not stored. |

Redis Stack (RediSearch) gives the shared HNSW index. A plain Redis instance still works, but
the semantic index falls back to the in-process brute-force store, which is per replica.

## Trimming

| Key | Default | Meaning |
|---|---|---|
| `Trimming:Enabled` | `true` | Master switch. Runs before routing and caching. |
| `Trimming:HistoryWindowEnabled` | `true` | Keep only the most recent messages. |
| `Trimming:HistoryWindowMessages` | `12` | Message window. |
| `Trimming:DedupeContextEnabled` | `true` | Remove repeated context blocks. |
| `Trimming:StabilizeSystemPromptEnabled` | `true` | Normalize the system prompt for cache stability. |
| `Trimming:MaxTokensCapEnabled` | `false` | Cap output tokens per route. |
| `Trimming:DefaultMaxTokens` | `1024` | Cap when no route-specific value exists. |
| `Trimming:MaxTokensByRoute` | `mock-small: 512`, `mock-large: 1024` | Per-deployment output cap. |

## Routing

`Routing` accepts aliases, policies, experiments, resilience and deployments. See
[ARCHITECTURE.md](ARCHITECTURE.md#routing) for the JSON shape.

| Key | Default | Meaning |
|---|---|---|
| `Routing:Aliases` | `tg-cheap`, `tg-premium`, `tg-auto` | Virtual models resolved to a chain, policy or experiment. |
| `Routing:Policies` | `auto-v1` | Ordered rules plus a default target. |
| `Routing:Deployments` | `mock-small`, `mock-large` | Provider, deployment, model, base URL, price and timeout. |
| `Routing:Resilience:RetryCount` | `1` | Retries for transient provider failures. |
| `Routing:Resilience:RetryBaseDelayMs` | `100` | Base backoff. |
| `Routing:Resilience:RetryMaxDelayMs` | `1000` | Backoff ceiling. |
| `Routing:Resilience:CircuitFailureThreshold` | `5` | Consecutive failures before opening a circuit. |
| `Routing:Resilience:CircuitBreakSeconds` | `30` | Open-circuit duration. |

`POST /admin/v1/routing` / `PUT /admin/v1/routing` validate the config and keep version history.

## Providers

| Key | Default | Meaning |
|---|---|---|
| `Providers:AllowedHosts` | OpenAI, Azure OpenAI, localhost | SSRF allowlist. Empty means unrestricted; production should always set it. Local plain HTTP is allowed for development only. |
| `Providers:Mock:DefaultLatencyMs` | `20` | Simulated provider latency. Set to `0` for load tests. |
| `Providers:Mock:TokenPerWord` | `1.3` | Mock token estimator. |
| `Providers:Mock:CachedPromptTokens` | `0` | Simulated provider prompt-cache hits. |
| `Providers:OpenAICompat:BaseUrl` | empty | OpenAI-compatible endpoint, e.g. `https://api.openai.com/v1`. |
| `Providers:OpenAICompat:ApiKey` | empty | Provider key. Use a secret. |
| `Providers:AzureOpenAI:Endpoint` | empty | Azure OpenAI resource endpoint. |
| `Providers:AzureOpenAI:ApiKey` | empty | Azure key. Use a secret. |
| `Providers:AzureOpenAI:ApiVersion` | `2024-10-21` | Azure API version. |

## Embeddings

The semantic cache embeds the last user message with the configured embedder. `Mock` is the
default deterministic lexical embedder used by tests and the committed tuning report. Real
providers call an OpenAI-compatible `/embeddings` endpoint or an Azure OpenAI deployment.

| Key | Default | Meaning |
|---|---|---|
| `Embeddings:Provider` | `Mock` | `Mock`, `OpenAICompat` (alias `OpenAI`) or `AzureOpenAI` (alias `Azure`). Any other value fails startup. |
| `Embeddings:Model` | `text-embedding-3-small` | Model name sent in the request body (OpenAI-compatible) or used as the deployment fallback. |
| `Embeddings:Deployment` | empty | Azure OpenAI deployment name; falls back to `Model` when empty. |
| `Embeddings:Dimensions` | `512` | Expected vector size. Must match the model output or calls fail; the mock default is 512. |
| `Embeddings:BaseUrl` | empty | OpenAI-compatible base URL (`https://api.openai.com/v1` when empty, or a full `/embeddings` URL). Bearer `Authorization` header. |
| `Embeddings:Endpoint` | empty | Azure OpenAI resource endpoint, e.g. `https://example.openai.azure.com`; `BaseUrl` is accepted as a fallback. |
| `Embeddings:ApiKey` | empty | Provider key. Use a secret or environment variable; empty fails the embedding call. |
| `Embeddings:ApiVersion` | `2024-10-21` | Azure OpenAI `api-version` query value. |
| `Embeddings:TimeoutMs` | `2000` | HTTP timeout floor is 100 ms; semantic cache failures fail open. |

Environment overrides use `__`, for example `Embeddings__Provider=AzureOpenAI`,
`Embeddings__Endpoint=https://example.openai.azure.com`, `Embeddings__Deployment=embed`,
`Embeddings__ApiKey=...`, `Embeddings__Dimensions=1536`. Add the provider host to
`Providers:AllowedHosts` when it is not one of the shipped allowlist entries. The threshold tuner
reads the same provider settings through `TOKENGATE_EMBEDDINGS_*` variables and
`./scripts/semantic-tune.ps1 -Provider OpenAICompat|AzureOpenAI` (see
[benchmark/semantic-tuning.md](benchmark/semantic-tuning.md)); real sweeps write
`semantic-tuning-real.md`/`.csv` rather than overwriting the committed mock report.

## Auth and budgets

| Key | Default | Meaning |
|---|---|---|
| `Auth:DevTenantKey` | `tg_live_dev_only_change_me` | Bootstrap gateway key. Change it before exposing the gateway. |
| `Auth:DevAdminKey` | `tg_admin_dev_only_change_me` | Bootstrap admin key. |
| `Auth:DevTenantId` | `01JDEV0000000000000000000` | Bootstrap tenant id (ULID). |
| `Auth:DevTenantName` | `Demo` | Bootstrap tenant name. |
| `Auth:UserHashSecret` | `dev-only-secret-change-me` | HMAC secret for user identifiers. Rotating it breaks sticky experiments and user joins. |
| `Budgets:Enabled` | `true` | Enforce budgets. |
| `Budgets:Store` | `Memory` | `Memory` or the database-backed store. |
| `Budgets:DefaultSoftPercent` | `80` | Alert threshold. |
| `Budgets:FailClosed` | `false` | When true, a budget-store failure rejects requests; when false it fails open. |
| `Budgets:DefaultMaxOutputTokens` | `512` | Default output cap used by the budget service. |

## Payload logging, evaluation and redaction

| Key | Default | Meaning |
|---|---|---|
| `PayloadLogging:Enabled` | `true` | Store request/response payloads. Keys can opt out. |
| `PayloadLogging:SampleRate` | `1.0` | Fraction of requests logged. |
| `PayloadLogging:RetentionDays` | `30` | Retention before cleanup. |
| `PayloadLogging:MaxPromptChars` | `20000` | Truncation limit. |
| `PayloadLogging:MaxResponseChars` | `20000` | Truncation limit. |
| `Evaluation:Enabled` | `true` | Run the LLM-as-judge worker. |
| `Evaluation:SampleRate` | `0.05` | Fraction of requests judged. |
| `Evaluation:WorkerIntervalSeconds` | `60` | Poll interval. |
| `Evaluation:BatchSize` | `25` | Rows per batch. |
| `Evaluation:JudgeDeployment` | `mock-large` | Deployment used as the judge. |
| `Redaction:CustomPatterns` | empty | Additional regex patterns applied before storage. |

## Observability

| Key | Meaning |
|---|---|
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | When set, the API exports requests, dependencies and logs through Azure Monitor OpenTelemetry. Unset in tests and local runs. |
| `Logging:LogLevel:Default` | Standard .NET logging level. |
| `/healthz` | Liveness: process is up, plus service name and version. |
| `/readyz` | Readiness: database, cache provider and metering counters. |
| `/admin/v1/system/health` | Admin dashboard payload: database latency, cache and semantic counters, metering counters, routing version, replica and uptime. No secrets. |

## Config transfer

`GET /admin/v1/config/export` and `POST /admin/v1/config/import?dryRun=` move routing, pricing and
budget scopes between installations. The bundle excludes gateway keys, key hashes, provider
credentials and the user-hash secret. Import is additive and idempotent: routing is applied only
when it differs from the newest persisted version, prices only when no identical effective-dated
row exists, budgets only for a new tenant/team/app scope. Nothing is deleted.

```powershell
./scripts/config-export.ps1 -OutFile config/production.json
./scripts/config-import.ps1 -InFile config/production.json -DryRun
./scripts/config-import.ps1 -InFile config/production.json
```

The admin key is required (gateway keys receive `403` on `/admin` paths). See
[RUNBOOK.md](RUNBOOK.md#config-export-and-import) for caveats.

## Backup and migration environment

The database CLI modes read the normal `Database:*` settings. The scripts in `scripts/` set them:

| Mode | Purpose |
|---|---|
| `--migrate` | Apply the provider-specific migration set and exit. |
| `--backup <path> [--force]` | SQLite `VACUUM INTO`; SQL Server `BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM`. |
| `--restore <path> --yes` | Verify and restore; destructive. |

Alerting is configured at deployment time, not in the API: `alertEmail` and `alertsEnabled` in
`deploy/azure/main.bicep` (or `-AlertEmail`/`-NoAlerts` on `deploy/azure/deploy.ps1`). See
[SLO.md](SLO.md) for thresholds.

## Multi-instance coordination

| Key | Default | Meaning |
|---|---|---|
| `Cluster:ConfigSyncEnabled` | `true` | Poll the `ConfigVersions` table and apply routing updates made by other replicas. |
| `Cluster:ConfigSyncSeconds` | `5` | Poll interval. This is the worst-case delay before an admin routing update is live on every replica. |

Admin routing updates are written to the database before they are applied locally, so a replica
that restarts or misses the update catches up on the next poll. A malformed or invalid version is
skipped and the last good configuration stays live.

The metering writer is idempotent per request ULID. When a batch fails because another replica
already inserted one of the rows, the writer retries row by row and keeps the rest of the batch.
A genuine database outage still drops the batch without one connection attempt per row.

## Environment examples

```bash
export ASPNETCORE_URLS=http://+:8080
export Database__Provider=SqlServer
export Database__ConnectionString='Server=tcp:...;Database=tokengate;...'
export Redis__Enabled=true
export Redis__ConnectionString='redis:6380,password=...,ssl=True'
export Cache__Provider=Redis
export Auth__DevTenantKey='tg_live_...'
export Auth__DevAdminKey='tg_admin_...'
export Providers__OpenAICompat__ApiKey="$OPENAI_API_KEY"
export Cluster__ConfigSyncSeconds=5
```
