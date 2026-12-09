/** Typed shapes for the TokenGate admin API. */

export type Role = 'admin' | 'viewer' | 'gateway';

export interface Profile {
  keyId: string;
  keyPrefix: string;
  role: Role;
  tenantId: string;
  teamId: string | null;
  defaultApp: string | null;
  allowLogging: boolean;
  lastUsedAt: string | null;
}

export interface UsageSummary {
  requests: number;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
  cacheHits: number;
  cacheHitRatio: number;
  tokensSaved: number;
  costAvoidedUsd: number;
}

export interface UsageTimeSeriesPoint {
  bucketStart: string;
  requests: number;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
  cacheHits: number;
}

export interface UsageBreakdownRow {
  key: string;
  requests: number;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
}

export interface RequestRecord {
  id: string;
  tenantId: string;
  teamId: string | null;
  keyId: string;
  app: string | null;
  feature: string | null;
  userHash: string | null;
  tags: string | null;
  experimentId: string | null;
  variant: string | null;
  requestedModel: string;
  servedDeployment: string | null;
  routeReason: string | null;
  fallbackFrom: string | null;
  cacheStatus: string;
  similarity: number | null;
  streamed: boolean;
  internal: boolean;
  promptTokens: number;
  completionTokens: number;
  cachedPromptTokens: number;
  tokensEstimated: boolean;
  tokensSaved: number;
  costUsd: number;
  costAvoidedUsd: number;
  latencyMs: number;
  ttfbMs: number | null;
  statusCode: number;
  errorCode: string | null;
  finishReason: string | null;
  createdAt: string;
}

export interface RequestPage {
  data: RequestRecord[];
  nextCursor: string | null;
}

export interface BudgetRow {
  id: string;
  tenantId: string;
  teamId: string | null;
  app: string | null;
  monthlyUsd: number;
  softPercent: number;
  hardLimit: boolean;
  period: string;
  spentUsd: number;
  remainingUsd: number;
  usedPercent: number;
}

export interface AlertRow {
  id: string;
  tenantId: string;
  budgetId: string | null;
  type: string;
  thresholdPercent: number;
  period: string;
  message: string;
  createdAt: string;
  delivered: boolean;
  deliveryError: string | null;
}

export interface ApiKeyRow {
  id: string;
  tenantId: string;
  teamId: string | null;
  defaultApp: string | null;
  keyPrefix: string;
  isAdmin: boolean;
  isViewer: boolean;
  role: Role;
  allowLogging: boolean;
  lastUsedAt: string | null;
  createdAt: string;
  revokedAt: string | null;
}

export interface CreatedKey extends ApiKeyRow {
  key: string;
  warning: string;
}

export interface TenantRow {
  id: string;
  name: string;
  createdAt: string;
  teams: number;
  keys: number;
}

export interface TeamRow {
  id: string;
  tenantId: string;
  name: string;
  keys: number;
}

export interface AuditRow {
  id: string;
  tenantId: string | null;
  actorKeyId: string;
  actorPrefix: string;
  actorRole: string;
  action: string;
  targetType: string;
  targetId: string | null;
  detail: string | null;
  createdAt: string;
}

export interface SetupStatus {
  required: boolean;
  productName: string;
  devKeyAvailable: boolean;
}

export interface SetupResult {
  tenantId: string;
  teamId: string | null;
  tenantName: string;
  keyPrefix: string;
  key: string;
  warning: string;
  sample: {
    baseUrl: string;
    curl: string;
    python: string;
  };
}

export interface PriceRow {
  id: string;
  deployment: string;
  inPer1MUsd: number;
  outPer1MUsd: number;
  cachedInPer1MUsd: number | null;
  effectiveFrom: string;
}

export interface CacheStats {
  provider: string;
  enabled: boolean;
  hits: number;
  misses: number;
  bypasses: number;
  stores: number;
  errors: number;
  entries: number;
  approximateBytes: number;
  tokensSaved: number;
  costAvoidedUsd: number;
  hitRatio: number;
}

export interface RoutingVersionRow {
  version: number;
  createdAt: string;
  createdBy: string | null;
  comment: string | null;
}

export interface RoutingConfigResponse {
  version?: number;
  config: Record<string, unknown>;
}

export interface MeteringStats {
  enqueued: number;
  written: number;
  dropped: number;
  failed: number;
}

export interface RuntimeInfo {
  cache: {
    provider: string;
    enabled: boolean;
    maxTemperature: number;
    ttlHours: number;
    semanticEnabled: boolean;
  };
  budgets: {
    enabled: boolean;
    store: string;
    defaultSoftPercent: number;
    failClosed: boolean;
  };
  routing: {
    deployments: string[];
    aliases: string[];
    policies: string[];
    retryCount: number;
    circuitFailureThreshold: number;
    circuitBreakSeconds: number;
  };
  providers: {
    mock: boolean;
    openAiCompat: boolean;
    azureOpenAi: boolean;
  };
  payloadLogging: string;
}

export interface BudgetInput {
  tenantId?: string | null;
  teamId?: string | null;
  app?: string | null;
  monthlyUsd: number;
  softPercent?: number | null;
  hardLimit?: boolean | null;
}

export interface PageEnvelope<T> {
  data: T[];
}

export interface DateRange {
  from: Date;
  to: Date;
}
