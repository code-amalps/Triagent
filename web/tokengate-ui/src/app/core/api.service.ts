import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  AlertRow,
  ApiKeyRow,
  BudgetInput,
  BudgetRow,
  CacheStats,
  CreatedKey,
  DateRange,
  MeteringStats,
  PageEnvelope,
  PriceRow,
  RequestPage,
  RequestRecord,
  RoutingConfigResponse,
  RoutingVersionRow,
  RuntimeInfo,
  UsageBreakdownRow,
  UsageSummary,
  UsageTimeSeriesPoint,
} from './api.models';

export interface RequestFilter {
  from: string;
  to: string;
  tenant?: string | null;
  app?: string | null;
  feature?: string | null;
  model?: string | null;
  status?: number | null;
  cacheStatus?: string | null;
  streamed?: boolean | null;
}

const ADMIN = '/admin/v1';

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);

  summary(range: DateRange): Observable<UsageSummary> {
    return this.http.get<UsageSummary>(`${ADMIN}/usage/summary`, {
      params: this.rangeParams(range),
    });
  }

  timeSeries(range: DateRange, bucket: 'hour' | 'day'): Observable<UsageTimeSeriesPoint[]> {
    return this.http.get<UsageTimeSeriesPoint[]>(`${ADMIN}/usage/timeseries`, {
      params: this.rangeParams(range).set('bucket', bucket),
    });
  }

  breakdown(range: DateRange, by: string): Observable<UsageBreakdownRow[]> {
    return this.http.get<UsageBreakdownRow[]>(`${ADMIN}/usage/breakdown`, {
      params: this.rangeParams(range).set('by', by),
    });
  }

  requests(filter: RequestFilter, cursor: string | null, limit = 50): Observable<RequestPage> {
    let params = this.filterParams(filter).set('limit', limit);
    if (cursor) {
      params = params.set('cursor', cursor);
    }
    return this.http.get<RequestPage>(`${ADMIN}/requests`, { params });
  }

  request(id: string): Observable<RequestRecord> {
    return this.http.get<RequestRecord>(`${ADMIN}/requests/${id}`);
  }

  keys(): Observable<PageEnvelope<ApiKeyRow>> {
    return this.http.get<PageEnvelope<ApiKeyRow>>(`${ADMIN}/keys`);
  }

  createKey(body: {
    tenantId?: string | null;
    teamId?: string | null;
    defaultApp?: string | null;
    isAdmin?: boolean;
    allowLogging?: boolean;
  }): Observable<CreatedKey> {
    return this.http.post<CreatedKey>(`${ADMIN}/keys`, body);
  }

  updateKey(
    id: string,
    body: { defaultApp?: string | null; allowLogging?: boolean | null; revoked?: boolean | null },
  ): Observable<unknown> {
    return this.http.patch(`${ADMIN}/keys/${id}`, body);
  }

  revokeKey(id: string): Observable<void> {
    return this.http.delete<void>(`${ADMIN}/keys/${id}`);
  }

  prices(): Observable<PageEnvelope<PriceRow>> {
    return this.http.get<PageEnvelope<PriceRow>>(`${ADMIN}/pricing`);
  }

  createPrice(body: {
    deployment: string;
    inPer1MUsd: number;
    outPer1MUsd: number;
    cachedInPer1MUsd?: number | null;
    effectiveFrom?: string | null;
  }): Observable<PriceRow> {
    return this.http.post<PriceRow>(`${ADMIN}/pricing`, body);
  }

  budgets(): Observable<PageEnvelope<BudgetRow>> {
    return this.http.get<PageEnvelope<BudgetRow>>(`${ADMIN}/budgets`);
  }

  createBudget(body: BudgetInput): Observable<BudgetRow> {
    return this.http.post<BudgetRow>(`${ADMIN}/budgets`, body);
  }

  updateBudget(id: string, body: Partial<BudgetInput>): Observable<BudgetRow> {
    return this.http.patch<BudgetRow>(`${ADMIN}/budgets/${id}`, body);
  }

  alerts(limit = 100): Observable<PageEnvelope<AlertRow>> {
    return this.http.get<PageEnvelope<AlertRow>>(`${ADMIN}/alerts`, {
      params: new HttpParams().set('limit', limit),
    });
  }

  routing(): Observable<RoutingConfigResponse> {
    return this.http.get<RoutingConfigResponse>(`${ADMIN}/routing`);
  }

  putRouting(config: unknown): Observable<unknown> {
    return this.http.put(`${ADMIN}/routing`, config);
  }

  routingVersions(): Observable<PageEnvelope<RoutingVersionRow>> {
    return this.http.get<PageEnvelope<RoutingVersionRow>>(`${ADMIN}/routing/versions`);
  }

  routingVersion(version: number): Observable<RoutingConfigResponse> {
    return this.http.get<RoutingConfigResponse>(`${ADMIN}/routing/versions/${version}`);
  }

  cacheStats(): Observable<CacheStats> {
    return this.http.get<CacheStats>(`${ADMIN}/cache/stats`);
  }

  purgeCache(tenant?: string | null): Observable<{ purged: number; tenant: string | null }> {
    let params = new HttpParams();
    if (tenant) {
      params = params.set('tenant', tenant);
    }
    return this.http.post<{ purged: number; tenant: string | null }>(
      `${ADMIN}/cache/purge`,
      null,
      { params },
    );
  }

  metering(): Observable<MeteringStats> {
    return this.http.get<MeteringStats>(`${ADMIN}/metering/stats`);
  }

  runtime(): Observable<RuntimeInfo> {
    return this.http.get<RuntimeInfo>(`${ADMIN}/runtime`);
  }

  seed(): Observable<unknown> {
    return this.http.post(`${ADMIN}/seed`, null);
  }

  private rangeParams(range: DateRange): HttpParams {
    return new HttpParams()
      .set('from', range.from.toISOString())
      .set('to', range.to.toISOString());
  }

  private filterParams(filter: RequestFilter): HttpParams {
    let params = new HttpParams()
      .set('from', filter.from)
      .set('to', filter.to);

    const entries: Array<[string, string | number | boolean | null | undefined]> = [
      ['tenant', filter.tenant],
      ['app', filter.app],
      ['feature', filter.feature],
      ['model', filter.model],
      ['status', filter.status ?? undefined],
      ['cacheStatus', filter.cacheStatus ?? undefined],
      ['streamed', filter.streamed ?? undefined],
    ];

    for (const [key, value] of entries) {
      if (value !== null && value !== undefined && value !== '') {
        params = params.set(key, String(value));
      }
    }

    return params;
  }
}
