import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { describe, expect, it } from 'vitest';
import { RequestsPage } from './requests';

describe('RequestsPage filters', () => {
  async function createPage() {
    await TestBed.configureTestingModule({
      imports: [RequestsPage],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();

    const fixture = TestBed.createComponent(RequestsPage);
    const http = TestBed.inject(HttpTestingController);
    const initial = http.expectOne((request) => request.url.endsWith('/admin/v1/requests'));
    initial.flush({ data: [], nextCursor: null });
    await fixture.whenStable();
    return { page: fixture.componentInstance, http };
  }

  function input(value: string): Event {
    return { target: { value } } as unknown as Event;
  }

  it('serializes app, feature, model, status, cache and streaming filters', async () => {
    const { page, http } = await createPage();

    page.setApp(input('support'));
    let request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('app')).toBe('support');
    request.flush({ data: [], nextCursor: null });

    page.setFeature(input('summarize'));
    request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('feature')).toBe('summarize');
    request.flush({ data: [], nextCursor: null });

    page.setModel(input('mock-small'));
    request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('model')).toBe('mock-small');
    request.flush({ data: [], nextCursor: null });

    page.setStatus(input('429'));
    request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('status')).toBe('429');
    request.flush({ data: [], nextCursor: null });

    page.setCache(input('HIT-EXACT'));
    request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('cacheStatus')).toBe('HIT-EXACT');
    request.flush({ data: [], nextCursor: null });

    page.setStreamed(input('false'));
    request = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(request.request.params.get('streamed')).toBe('false');
    request.flush({ data: [], nextCursor: null });

    http.verify();
  });

  it('appends pages and tracks the next cursor', async () => {
    const { page, http } = await createPage();

    page.reset();
    const first = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(first.request.params.get('limit')).toBe('50');
    first.flush({
      data: [record('01'), record('02')],
      nextCursor: '02',
    });

    expect(page.records().map((row) => row.id)).toEqual(['01', '02']);
    expect(page.nextCursor()).toBe('02');

    page.loadMore();
    const second = http.expectOne((r) => r.url.endsWith('/admin/v1/requests'));
    expect(second.request.params.get('cursor')).toBe('02');
    second.flush({ data: [record('03')], nextCursor: null });

    expect(page.records().map((row) => row.id)).toEqual(['01', '02', '03']);
    expect(page.nextCursor()).toBeNull();
    http.verify();
  });
});

function record(id: string) {
  return {
    id,
    tenantId: '01JDEV0000000000000000000',
    teamId: null,
    keyId: 'key',
    app: 'support',
    feature: null,
    userHash: null,
    tags: null,
    experimentId: null,
    variant: null,
    requestedModel: 'tg-cheap',
    servedDeployment: 'mock-small',
    routeReason: 'policy',
    fallbackFrom: null,
    cacheStatus: 'MISS',
    similarity: null,
    streamed: false,
    internal: false,
    promptTokens: 1,
    completionTokens: 1,
    cachedPromptTokens: 0,
    tokensEstimated: false,
    tokensSaved: 0,
    costUsd: 0.0001,
    costAvoidedUsd: 0,
    latencyMs: 20,
    ttfbMs: null,
    statusCode: 200,
    errorCode: null,
    finishReason: 'stop',
    createdAt: '2026-05-10T10:00:00Z',
  };
}
