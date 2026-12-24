import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';
import { vi } from 'vitest';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { AuditEventPage } from '../../core/api/generated/models/audit-event-page';
import { ExecutionDetailResponse } from '../../core/api/generated/models/execution-detail-response';
import { ExecutionResponse } from '../../core/api/generated/models/execution-response';
import { AuthStore } from '../../core/auth/auth.store';
import { EXECUTION_REALTIME_FACTORY, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { FakeRealtimeFactory } from '../../core/realtime/fake-realtime';
import { ExecutionTimelinePage } from './execution-timeline-page';

describe('ExecutionTimelinePage', () => {
  let http: HttpTestingController;
  let factory: FakeRealtimeFactory;
  let auth: AuthStore;
  let clipboardWrite: ReturnType<typeof vi.fn>;

  beforeEach(async () => {
    factory = new FakeRealtimeFactory();
    clipboardWrite = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: clipboardWrite }, configurable: true });
    await TestBed.configureTestingModule({
      imports: [ExecutionTimelinePage],
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api'), provideRouter([]),
        { provide: ActivatedRoute, useValue: { paramMap: of(convertToParamMap({ id: 'exec-1' })), snapshot: { paramMap: convertToParamMap({ id: 'exec-1' }) } } },
        { provide: EXECUTION_REALTIME_FACTORY, useValue: factory },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthStore);
    setUser(auth, 'Viewer');
  });

  afterEach(() => http.verify());

  async function createAndLoad(detail = executionDetail(), audit = auditPage()) {
    const fixture = TestBed.createComponent(ExecutionTimelinePage);
    fixture.detectChanges();
    http.expectOne('/api/executions/exec-1').flush(detail);
    await fixture.whenStable();
    const auditRequest = http.expectOne(req => req.url === '/api/audit-events');
    expect(auditRequest.request.params.get('ExecutionId')).toBe('exec-1');
    expect(auditRequest.request.params.get('PageSize')).toBe('100');
    auditRequest.flush(audit);
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('renders the step timeline with redacted input and output for a Viewer', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    const steps = element.querySelectorAll('[data-testid="timeline-step"]');
    expect(steps).toHaveLength(1);
    expect(steps[0].textContent).toContain('Classify');
    expect(steps[0].textContent).toContain('Succeeded');
    expect(steps[0].textContent).toContain('420 ms');
    expect(steps[0].textContent).toContain('120 / 30');
    expect(element.querySelector('[data-testid="live-status"]')?.textContent).toContain('Live status: Running (None)');

    const input = element.querySelector('[data-testid="step-input"]')?.textContent ?? '';
    const output = element.querySelector('[data-testid="step-output"]')?.textContent ?? '';
    expect(input).toContain('[redacted-email]');
    expect(input).not.toContain('ana.silva@example.test');
    expect(output).toContain('[redacted-phone]');
    expect(output).not.toContain('555-123-4567');
    expect(output).toContain('order_status');

    expect(element.querySelector('[data-testid="cancel-execution"]')).toBeNull();
    expect(element.querySelector('[data-testid="retry-execution"]')).toBeNull();
  });

  it('switches between LLM calls, approvals and audit tabs', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    const tab = (label: string) => Array.from(element.querySelectorAll<HTMLButtonElement>('[role="tab"]')).find(button => button.textContent?.includes(label))!;

    tab('LLM calls').click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="llm-table"]')?.textContent).toContain('HeuristicMock');
    expect(element.querySelector('[data-testid="llm-table"]')?.textContent).toContain('classify-v1');
    expect(element.querySelector('[data-testid="llm-table"]')?.textContent).toContain('$0.0012');

    tab('Approvals').click();
    fixture.detectChanges();
    const approval = element.querySelector('[data-testid="approval-card"]');
    expect(approval?.textContent).toContain('billing.issue_refund');
    expect(approval?.textContent).toContain('WriteHigh');
    expect(approval?.textContent).toContain('Above support cap');
    expect(approval?.textContent).toContain('POL-010');
    expect(approval?.textContent).toContain('[redacted-email]');
    expect(approval?.textContent).not.toContain('ana.silva@example.test');

    tab('Audit').click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="audit-table"]')?.textContent).toContain('execution.requested');
    expect(element.querySelector('[data-testid="audit-table"]')?.textContent).toContain('corr-1234567890abcdef');
  });

  it('copies the correlation id with accessible feedback', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    const copy = element.querySelector<HTMLButtonElement>('[data-testid="copy-correlation"]')!;
    expect(copy.textContent?.trim()).toBe('Copy');
    expect(element.querySelector('[data-testid="correlation-id"]')?.textContent).toContain('corr-1234567890abcdef');

    copy.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(clipboardWrite).toHaveBeenCalledWith('corr-1234567890abcdef');
    expect(copy.textContent?.trim()).toBe('Copied');
    expect(element.textContent).toContain('Correlation ID copied to clipboard.');
  });

  it('updates status live and refreshes details and audit events', async () => {
    auth.token.set('synthetic.jwt.value');
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    await TestBed.inject(ExecutionRealtimeService).connect();

    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-1', status: 'Succeeded', outcome: 'Resolved' });
    fixture.detectChanges();

    expect(element.querySelector('.title-row')?.textContent).toContain('Succeeded');
    expect(element.querySelector('[data-testid="execution-outcome"]')?.textContent).toContain('Resolved');
    expect(element.querySelector('[data-testid="live-status"]')?.textContent).toContain('Final status: Succeeded (Resolved)');
    expect(element.textContent).toContain('Execution status changed to Succeeded (Resolved).');

    const refresh = http.expectOne('/api/executions/exec-1');
    const audit = http.expectOne(req => req.url === '/api/audit-events');
    refresh.flush(executionDetail({ status: 'Succeeded', outcome: 'Resolved', completedAt: '2026-12-24T09:30:03Z' }));
    audit.flush(auditPage());
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.querySelector('.title-row')?.textContent).toContain('Succeeded');
    expect(element.textContent).toContain('Final status: Succeeded (Resolved)');
  });

  it('lets an Operator cancel an active execution and then retry it', async () => {
    setUser(auth, 'Operator');
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    const cancel = element.querySelector<HTMLButtonElement>('[data-testid="cancel-execution"]');
    expect(cancel).not.toBeNull();
    cancel?.click();
    fixture.detectChanges();

    const cancelRequest = http.expectOne('/api/executions/exec-1/cancel');
    expect(cancelRequest.request.method).toBe('POST');
    cancelRequest.flush(executionResponse({ status: 'Cancelled', outcome: 'None', completedAt: '2026-12-24T09:31:00Z' }));
    await fixture.whenStable();
    http.expectOne('/api/executions/exec-1').flush(executionDetail({ status: 'Cancelled', outcome: 'None', completedAt: '2026-12-24T09:31:00Z' }));
    await fixture.whenStable();
    http.expectOne(req => req.url === '/api/audit-events').flush(auditPage());
    await fixture.whenStable();
    await Promise.resolve();
    fixture.detectChanges();

    expect(element.querySelector('.title-row')?.textContent).toContain('Cancelled');
    expect(element.querySelector('[data-testid="cancel-execution"]')).toBeNull();
    const retry = element.querySelector<HTMLButtonElement>('[data-testid="retry-execution"]');
    expect(retry).not.toBeNull();
    expect(retry?.disabled).toBe(false);

    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    retry?.click();
    fixture.detectChanges();
    const retryRequest = http.expectOne('/api/executions/exec-1/retry');
    expect(retryRequest.request.method).toBe('POST');
    retryRequest.flush({ executionId: 'exec-2' }, { status: 202, statusText: 'Accepted' });
    await vi.waitFor(() => expect(navigate).toHaveBeenCalledWith(['/executions', 'exec-2']));
  });

  it('renders an error state when the execution does not exist', async () => {
    const fixture = TestBed.createComponent(ExecutionTimelinePage);
    fixture.detectChanges();
    http.expectOne('/api/executions/exec-1').flush({ title: 'Not found' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Execution could not be loaded');
  });
});

function setUser(auth: AuthStore, role: 'Viewer' | 'Operator' | 'Approver' | 'Admin'): void {
  auth.user.set({ userId: 'u1', tenantId: 't1', email: `${role.toLowerCase()}@acme-retail.test`, displayName: role, role });
}

function executionResponse(overrides: Partial<ExecutionResponse> = {}): ExecutionResponse {
  return {
    id: 'exec-1', ticketId: 'ticket-1', agentId: 'agent-1', agentVersion: 1, agentConfigSnapshot: {}, status: 'Running',
    outcome: 'None', correlationId: 'corr-1234567890abcdef', initiatedByUserId: 'user-1', createdAt: '2026-12-24T09:30:00Z',
    startedAt: '2026-12-24T09:30:01Z', completedAt: null, promptTokens: 120, completionTokens: 30, costUsd: 0.0012, error: null,
    ...overrides,
  };
}

function executionDetail(overrides: Partial<ExecutionDetailResponse> = {}): ExecutionDetailResponse {
  return {
    id: 'exec-1', ticketId: 'ticket-1', agentId: 'agent-1', agentVersion: 1, agentConfigSnapshot: {}, status: 'Running',
    outcome: 'None', correlationId: 'corr-1234567890abcdef', initiatedByUserId: 'user-1', createdAt: '2026-12-24T09:30:00Z',
    startedAt: '2026-12-24T09:30:01Z', completedAt: null, promptTokens: 120, completionTokens: 30, costUsd: 0.0012, error: null,
    steps: [{
      id: 'step-1', seq: 1, kind: 'Classify', name: 'Classify ticket', status: 'Succeeded',
      input: { ticket: { subject: 'Where is my order?', customerEmail: 'ana.silva@example.test' } },
      output: { category: 'order_status', contactPhone: '555-123-4567' },
      idempotencyKey: null, error: null, startedAt: '2026-12-24T09:30:01Z', endedAt: '2026-12-24T09:30:02Z',
      latencyMs: 420, tokensIn: 120, tokensOut: 30,
    }],
    llmCalls: {
      count: 1, promptTokens: 120, completionTokens: 30, costUsd: 0.0012, latencyMs: 420,
      calls: [{
        id: 'call-1', stepId: 'step-1', purpose: 'classify', provider: 'HeuristicMock', model: 'heuristic-mock-v1',
        promptVersion: 'classify-v1', promptTokens: 120, completionTokens: 30, costUsd: 0.0012, latencyMs: 420,
        status: 'Succeeded', createdAt: '2026-12-24T09:30:01Z',
      }],
    },
    approvals: [{
      id: 'appr-1', stepId: 'step-2', toolName: 'billing.issue_refund', proposedArgs: { amount: 42, email: 'ana.silva@example.test' },
      argsHash: 'hash-abcdef123456', riskLevel: 'WriteHigh', reason: 'Above support cap', policyRuleIds: ['POL-010'], status: 'Pending',
      requestedAt: '2026-12-24T09:30:02Z', expiresAt: '2026-12-25T09:30:02Z', decidedByUserId: null, decidedAt: null, decisionNote: null,
    }],
    ...overrides,
  };
}

function auditPage(): AuditEventPage {
  return {
    page: 1, pageSize: 100, total: 1,
    items: [{
      id: 'audit-1', occurredAt: '2026-12-24T09:30:00Z', actorType: 'User', actorId: 'user-1', action: 'execution.requested',
      entityType: 'execution', entityId: 'exec-1', correlationId: 'corr-1234567890abcdef', executionId: 'exec-1',
      reason: null, inputHash: null, summary: { ticketId: 'ticket-1' },
    }],
  };
}
