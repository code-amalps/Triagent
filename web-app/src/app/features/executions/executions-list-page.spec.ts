import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { ExecutionResponse } from '../../core/api/generated/models/execution-response';
import { AuthStore } from '../../core/auth/auth.store';
import { EXECUTION_REALTIME_FACTORY, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { FakeRealtimeFactory } from '../../core/realtime/fake-realtime';
import { ExecutionsListPage } from './executions-list-page';

describe('ExecutionsListPage', () => {
  let http: HttpTestingController;
  let factory: FakeRealtimeFactory;

  beforeEach(async () => {
    factory = new FakeRealtimeFactory();
    await TestBed.configureTestingModule({
      imports: [ExecutionsListPage],
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api'), provideRouter([]),
        { provide: EXECUTION_REALTIME_FACTORY, useValue: factory },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthStore).user.set({ userId: 'u1', tenantId: 't1', email: 'viewer@acme-retail.test', displayName: 'Viewer', role: 'Viewer' });
  });

  afterEach(() => http.verify());

  it('lists executions with status chips and opens detail links', async () => {
    const fixture = TestBed.createComponent(ExecutionsListPage);
    fixture.detectChanges();
    const request = http.expectOne(req => req.url === '/api/executions');
    expect(request.request.params.get('Page')).toBe('1');
    expect(request.request.params.get('PageSize')).toBe('20');
    expect(request.request.params.has('status')).toBe(false);
    request.flush(page([execution('exec-1', 'Succeeded', 'Resolved')], 1, 1));
    await fixture.whenStable();
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    const rows = element.querySelectorAll('[data-testid="execution-row"]');
    expect(rows).toHaveLength(1);
    expect(rows[0].textContent).toContain('Succeeded');
    expect(rows[0].textContent).toContain('Resolved');
    expect(rows[0].textContent).toContain('corr-123');
    expect(element.querySelector('[data-testid="execution-link"]')?.getAttribute('href')).toBe('/executions/exec-1');
    expect(element.textContent).toContain('1 execution');
  });

  it('applies status and outcome filters and paginates', async () => {
    const fixture = TestBed.createComponent(ExecutionsListPage);
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions').flush(page([execution('exec-1', 'Failed', 'Escalated')], 1, 45));
    await fixture.whenStable();
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    const statusSelect = element.querySelector<HTMLSelectElement>('select[name="status"]')!;
    statusSelect.value = 'Failed';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    let filtered = http.expectOne(req => req.url === '/api/executions' && req.params.get('status') === 'Failed');
    expect(filtered.request.params.has('outcome')).toBe(false);
    filtered.flush(page([execution('exec-1', 'Failed', 'Escalated')], 1, 45));
    await fixture.whenStable();
    fixture.detectChanges();

    const outcomeSelect = element.querySelector<HTMLSelectElement>('select[name="outcome"]')!;
    outcomeSelect.value = 'Escalated';
    outcomeSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    filtered = http.expectOne(req => req.url === '/api/executions' && req.params.get('status') === 'Failed' && req.params.get('outcome') === 'Escalated');
    filtered.flush(page([execution('exec-1', 'Failed', 'Escalated')], 1, 45));
    await fixture.whenStable();
    fixture.detectChanges();

    const next = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Next');
    expect(next?.disabled).toBe(false);
    next?.click();
    fixture.detectChanges();
    const secondPage = http.expectOne(req => req.url === '/api/executions' && req.params.get('Page') === '2');
    secondPage.flush(page([execution('exec-2', 'Running', 'None')], 2, 45));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('Page 2 of 3');
    expect(element.textContent).toContain('Running');
  });

  it('shows an empty state and recovers with cleared filters', async () => {
    const fixture = TestBed.createComponent(ExecutionsListPage);
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions').flush(page([], 1, 0));
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('No executions match these filters');

    fixture.componentInstance.onFilter('status', { target: { value: 'Failed' } } as unknown as Event);
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions' && req.params.get('status') === 'Failed').flush(page([], 1, 0));
    await fixture.whenStable();
    fixture.detectChanges();
    const clear = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Clear filters');
    clear?.click();
    fixture.detectChanges();
    const reset = http.expectOne(req => req.url === '/api/executions' && !req.params.has('status') && !req.params.has('outcome'));
    reset.flush(page([execution('exec-3', 'Queued', 'None')], 1, 1));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('Queued');
  });

  it('updates a loaded row when an ExecutionUpdated event arrives', async () => {
    const auth = TestBed.inject(AuthStore);
    auth.token.set('synthetic.jwt.value');
    const fixture = TestBed.createComponent(ExecutionsListPage);
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions').flush(page([execution('exec-1', 'Running', 'None')], 1, 1));
    await fixture.whenStable();
    fixture.detectChanges();
    await TestBed.inject(ExecutionRealtimeService).connect();

    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-1', status: 'Succeeded', outcome: 'Resolved' });
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    const row = element.querySelector('[data-testid="execution-row"]');
    expect(row?.textContent).toContain('Succeeded');
    expect(row?.textContent).toContain('Resolved');
    expect(element.textContent).toContain('is now Succeeded');
  });

  it('renders a retryable error state when the list fails', async () => {
    const fixture = TestBed.createComponent(ExecutionsListPage);
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions').flush({ title: 'Unavailable' }, { status: 503, statusText: 'Service Unavailable' });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Executions could not be loaded');
    const retry = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Try again');
    retry?.click();
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/executions').flush(page([execution('exec-1', 'Queued', 'None')], 1, 1));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="execution-row"]')).not.toBeNull();
  });
});

function execution(id: string, status: string, outcome: string): ExecutionResponse {
  return {
    id, ticketId: 'ticket-00000001', agentId: 'agent-1', agentVersion: 1, agentConfigSnapshot: {}, status, outcome,
    correlationId: 'corr-1234567890', initiatedByUserId: 'user-1', createdAt: '2026-12-24T09:30:00Z',
    startedAt: '2026-12-24T09:30:01Z', completedAt: null, promptTokens: 120, completionTokens: 30, costUsd: 0.0012, error: null,
  };
}

function page(items: ExecutionResponse[], pageNumber: number, total: number) {
  return { items, page: pageNumber, pageSize: 20, total };
}
