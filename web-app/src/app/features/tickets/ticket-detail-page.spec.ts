import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { vi } from 'vitest';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { TicketDetailResponse } from '../../core/api/generated/models/ticket-detail-response';
import { AuthStore } from '../../core/auth/auth.store';
import { EXECUTION_REALTIME_FACTORY, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { FakeRealtimeFactory } from '../../core/realtime/fake-realtime';
import { TicketDetailPage } from './ticket-detail-page';

describe('TicketDetailPage', () => {
  let http: HttpTestingController;
  let factory: FakeRealtimeFactory;
  let auth: AuthStore;

  beforeEach(async () => {
    factory = new FakeRealtimeFactory();
    await TestBed.configureTestingModule({
      imports: [TicketDetailPage],
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api'), provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'ticket-1' }) } } },
        { provide: EXECUTION_REALTIME_FACTORY, useValue: factory },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthStore);
    setUser(auth, 'Operator');
  });

  afterEach(() => http.verify());

  it('shows ticket and latest execution for a Viewer without run controls', async () => {
    setUser(auth, 'Viewer');
    const fixture = TestBed.createComponent(TicketDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/tickets/ticket-1').flush(detail());
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Where is my order?');
    expect(page.textContent).toContain('ana.silva@example.test');
    expect(page.textContent).toContain('Succeeded');
    expect(page.textContent).toContain('Resolved');
    expect(page.querySelector('[data-testid="run-agent"]')).toBeNull();
    const link = page.querySelector<HTMLAnchorElement>('a[href="/executions/exec-1"]');
    expect(link).not.toBeNull();
    expect(link?.textContent).toContain('View execution timeline');
  });

  it('queues a run for an Operator and opens the new execution timeline', async () => {
    const fixture = TestBed.createComponent(TicketDetailPage);
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    fixture.detectChanges();
    http.expectOne('/api/tickets/ticket-1').flush(detail({ latestExecution: null }));
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const button = page.querySelector<HTMLButtonElement>('[data-testid="run-agent"]');
    expect(button?.textContent?.trim()).toBe('Run agent');
    expect(button?.disabled).toBe(false);

    button?.click();
    fixture.detectChanges();
    const run = http.expectOne('/api/tickets/ticket-1/run');
    expect(run.request.method).toBe('POST');
    expect(run.request.body).toEqual({ agentId: null });
    run.flush({ executionId: 'exec-2' }, { status: 202, statusText: 'Accepted' });
    await fixture.whenStable();

    expect(navigate).toHaveBeenCalledWith(['/executions', 'exec-2']);
  });

  it('shows Retry for a terminal execution and disables duplicate runs while active', async () => {
    const fixture = TestBed.createComponent(TicketDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/tickets/ticket-1').flush(detail());
    await fixture.whenStable();
    fixture.detectChanges();

    let button = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('[data-testid="run-agent"]');
    expect(button?.textContent?.trim()).toBe('Retry agent');

    fixture.componentInstance.detail.set(detail({
      latestExecution: { id: 'exec-3', status: 'Running', outcome: 'None', createdAt: '2026-12-24T09:30:00Z' },
    }));
    fixture.detectChanges();
    button = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('[data-testid="run-agent"]');
    expect(button?.disabled).toBe(true);
    expect(button?.textContent?.trim()).toBe('Run in progress');
  });

  it('updates the latest execution status from live events', async () => {
    auth.token.set('synthetic.jwt.value');
    const fixture = TestBed.createComponent(TicketDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/tickets/ticket-1').flush(detail({
      latestExecution: { id: 'exec-1', status: 'Running', outcome: 'None', createdAt: '2026-12-24T09:30:00Z' },
    }));
    await fixture.whenStable();
    fixture.detectChanges();
    await TestBed.inject(ExecutionRealtimeService).connect();

    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-1', status: 'Succeeded', outcome: 'Resolved' });
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('[data-testid="latest-execution"]')?.textContent).toContain('Succeeded');
    expect(page.querySelector('[data-testid="latest-outcome"]')?.textContent).toContain('Resolved');

    const refresh = http.expectOne('/api/tickets/ticket-1');
    refresh.flush(detail({
      ticket: { ...ticket(), status: 'Resolved' },
      latestExecution: { id: 'exec-1', status: 'Succeeded', outcome: 'Resolved', createdAt: '2026-12-24T09:30:00Z' },
    }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('Resolved');
  });

  it('renders an error state when the ticket is unavailable', async () => {
    const fixture = TestBed.createComponent(TicketDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/tickets/ticket-1').flush({ title: 'Not found' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Ticket could not be loaded');
    expect(page.textContent).not.toContain('Where is my order?');
  });
});

function setUser(auth: AuthStore, role: 'Viewer' | 'Operator' | 'Approver' | 'Admin'): void {
  auth.user.set({ userId: 'u1', tenantId: 't1', email: `${role.toLowerCase()}@acme-retail.test`, displayName: role, role });
}

function ticket() {
  return {
    id: 'ticket-1', externalId: 'ACME-1001', source: 'webhook', subject: 'Where is my order?',
    body: 'My order has not arrived yet.', customerEmail: 'ana.silva@example.test', status: 'Escalated',
    category: 'order_status', priority: 'Normal', createdAt: '2026-12-24T09:00:00Z', updatedAt: '2026-12-24T09:31:00Z',
  };
}

function detail(overrides: Partial<TicketDetailResponse> = {}): TicketDetailResponse {
  return {
    ticket: ticket(),
    latestExecution: { id: 'exec-1', status: 'Succeeded', outcome: 'Resolved', createdAt: '2026-12-24T09:30:00Z' },
    ...overrides,
  };
}
