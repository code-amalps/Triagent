-- Reference schema (T-SQL flavored). EF Core migrations are the source of truth;
-- this file documents intent. Use TEXT/NVARCHAR and DATETIME2 equivalents on SQLite.

CREATE TABLE Tenants (
  Id            NVARCHAR(26) PRIMARY KEY,           -- ULID
  Name          NVARCHAR(200) NOT NULL,
  CreatedAt     DATETIME2 NOT NULL
);

CREATE TABLE Teams (
  Id NVARCHAR(26) PRIMARY KEY, TenantId NVARCHAR(26) NOT NULL REFERENCES Tenants(Id),
  Name NVARCHAR(200) NOT NULL
);

CREATE TABLE ApiKeys (
  Id NVARCHAR(26) PRIMARY KEY, TenantId NVARCHAR(26) NOT NULL REFERENCES Tenants(Id),
  TeamId NVARCHAR(26) NULL REFERENCES Teams(Id),
  DefaultApp NVARCHAR(100) NULL,
  KeyPrefix NVARCHAR(16) NOT NULL,
  KeyHash CHAR(64) NOT NULL UNIQUE,                 -- SHA-256 hex
  IsAdmin BIT NOT NULL DEFAULT 0,
  AllowLogging BIT NOT NULL DEFAULT 1,
  CreatedAt DATETIME2 NOT NULL, RevokedAt DATETIME2 NULL
);

CREATE TABLE Pricing (
  Id INT IDENTITY PRIMARY KEY,
  Deployment NVARCHAR(100) NOT NULL,
  InPer1MUsd DECIMAL(18,6) NOT NULL,
  OutPer1MUsd DECIMAL(18,6) NOT NULL,
  CachedInPer1MUsd DECIMAL(18,6) NULL,
  EffectiveFrom DATETIME2 NOT NULL
);
CREATE INDEX IX_Pricing_Dep_Eff ON Pricing(Deployment, EffectiveFrom DESC);

CREATE TABLE Requests (
  Id NVARCHAR(26) PRIMARY KEY,                      -- ULID, sortable by time
  TenantId NVARCHAR(26) NOT NULL, TeamId NVARCHAR(26) NULL, KeyId NVARCHAR(26) NOT NULL,
  App NVARCHAR(100) NULL, Feature NVARCHAR(100) NULL, UserHash CHAR(64) NULL,
  Tags NVARCHAR(400) NULL, ExperimentId NVARCHAR(100) NULL, Variant NVARCHAR(50) NULL,
  RequestedModel NVARCHAR(100) NOT NULL, ServedDeployment NVARCHAR(100) NULL,
  RouteReason NVARCHAR(200) NULL, FallbackFrom NVARCHAR(100) NULL,
  CacheStatus NVARCHAR(20) NOT NULL,                -- HIT-EXACT|HIT-SEMANTIC|MISS|BYPASS
  Similarity FLOAT NULL,
  Streamed BIT NOT NULL, Internal BIT NOT NULL DEFAULT 0,
  PromptTokens INT NOT NULL, CompletionTokens INT NOT NULL, CachedPromptTokens INT NOT NULL DEFAULT 0,
  TokensEstimated BIT NOT NULL DEFAULT 0,
  TokensSaved INT NOT NULL DEFAULT 0,               -- cache hit or trimming
  CostUsd DECIMAL(18,8) NOT NULL,
  CostAvoidedUsd DECIMAL(18,8) NOT NULL DEFAULT 0,  -- estimated cost if it had gone to requested/default model
  LatencyMs INT NOT NULL, TtfbMs INT NULL,
  StatusCode INT NOT NULL, ErrorCode NVARCHAR(100) NULL,
  FinishReason NVARCHAR(40) NULL,
  CreatedAt DATETIME2 NOT NULL
);
CREATE INDEX IX_Req_Tenant_Time ON Requests(TenantId, CreatedAt DESC);
CREATE INDEX IX_Req_App_Time ON Requests(TenantId, App, CreatedAt DESC);
CREATE INDEX IX_Req_Exp ON Requests(ExperimentId, Variant);

CREATE TABLE RequestPayloads (                      -- only when logging enabled; redacted
  RequestId NVARCHAR(26) PRIMARY KEY REFERENCES Requests(Id),
  PromptRedacted NVARCHAR(MAX) NOT NULL,
  ResponseRedacted NVARCHAR(MAX) NULL,
  RedactionCount INT NOT NULL DEFAULT 0,
  ExpiresAt DATETIME2 NOT NULL                      -- retention
);

CREATE TABLE Feedback (
  Id INT IDENTITY PRIMARY KEY, RequestId NVARCHAR(26) NOT NULL REFERENCES Requests(Id),
  Rating NVARCHAR(10) NOT NULL, Comment NVARCHAR(1000) NULL, CreatedAt DATETIME2 NOT NULL
);

CREATE TABLE EvalResults (
  Id INT IDENTITY PRIMARY KEY, RequestId NVARCHAR(26) NOT NULL REFERENCES Requests(Id),
  JudgeModel NVARCHAR(100) NOT NULL, RubricVersion NVARCHAR(20) NOT NULL,
  Correctness TINYINT NULL, Helpfulness TINYINT NULL, Groundedness TINYINT NULL,
  Reasoning NVARCHAR(2000) NULL, JudgeError NVARCHAR(200) NULL, CreatedAt DATETIME2 NOT NULL
);

CREATE TABLE Budgets (
  Id NVARCHAR(26) PRIMARY KEY, TenantId NVARCHAR(26) NOT NULL,
  ScopeType NVARCHAR(10) NOT NULL,                  -- tenant|team|app
  ScopeId NVARCHAR(100) NOT NULL,
  MonthlyUsd DECIMAL(18,2) NOT NULL, SoftPercent INT NOT NULL DEFAULT 80,
  HardLimit BIT NOT NULL DEFAULT 0
);

CREATE TABLE Alerts (
  Id INT IDENTITY PRIMARY KEY, TenantId NVARCHAR(26) NOT NULL, Type NVARCHAR(40) NOT NULL,
  Message NVARCHAR(500) NOT NULL, Payload NVARCHAR(MAX) NULL, CreatedAt DATETIME2 NOT NULL, AckedAt DATETIME2 NULL
);

CREATE TABLE UsageRollupsHourly (                   -- written by rollup worker for fast dashboards
  TenantId NVARCHAR(26) NOT NULL, BucketStart DATETIME2 NOT NULL,
  App NVARCHAR(100) NOT NULL, Feature NVARCHAR(100) NOT NULL, Deployment NVARCHAR(100) NOT NULL,
  Requests INT NOT NULL, CacheHits INT NOT NULL,
  PromptTokens BIGINT NOT NULL, CompletionTokens BIGINT NOT NULL,
  CostUsd DECIMAL(18,8) NOT NULL, CostAvoidedUsd DECIMAL(18,8) NOT NULL,
  PRIMARY KEY (TenantId, BucketStart, App, Feature, Deployment)
);

CREATE TABLE ConfigVersions (
  Id INT IDENTITY PRIMARY KEY, Kind NVARCHAR(20) NOT NULL,   -- routing|settings
  Json NVARCHAR(MAX) NOT NULL, CreatedAt DATETIME2 NOT NULL, CreatedBy NVARCHAR(100) NULL
);
