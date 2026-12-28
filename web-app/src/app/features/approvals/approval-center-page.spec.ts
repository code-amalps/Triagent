import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { ApprovalDetailResponse } from '../../core/api/generated/models/approval-detail-response';
import { ApprovalResponse } from '../../core/api/generated/models/approval-response';
import { roleGuard } from '../../core/auth/auth.guard';
import { AuthStore } from '../../core/auth/auth.store';
import { EXECUTION_REALTIME_FACTORY, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { FakeRealtimeFactory } from '../../core/realtime/fake-realtime';
import { routes } from '../../app.routes';
import { ApprovalCenterPage } from './approval-center-page';

describe('ApprovalCenterPage', () => {
  let http: HttpTestingController;
  let factory: FakeRealtimeFactory;
  let auth: AuthStore;

  beforeEach(async () => {
    factory = new FakeRealtimeFactory();
    await TestBed.configureTestingModule({
      imports: [ApprovalCenterPage],
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api'), provideRouter([]),
        { provide: EXECUTION_REALTIME_FACTORY, useValue: factory },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthStore);
    auth.user.set({ userId: 'approver-1', tenantId: 'tenant-1', email: 'approver@acme-retail.test', displayName: 'Avery Approver', role: 'Approver' });
  });

  afterEach(() => http.verify());

  async function createAndLoad(items: ApprovalResponse[] = [approval()], total = items.length): Promise<ComponentFixture<ApprovalCenterPage>> {
    const fixture = TestBed.createComponent(ApprovalCenterPage);
    fixture.detectChanges();
    const request = http.expectOne(req => req.url === '/api/approvals');
    expect(request.request.params.get('status')).toBe('Pending');
    expect(request.request.params.get('Page')).toBe('1');
    expect(request.request.params.get('PageSize')).toBe('20');
    request.flush(page(items, 1, total));
    await settle(fixture);
    return fixture;
  }

  async function openDrawer(fixture: ComponentFixture<ApprovalCenterPage>, id = 'appr-00000001', loaded = detail()): Promise<HTMLElement> {
    const element = fixture.nativeElement as HTMLElement;
    const row = element.querySelector<HTMLElement>(`[data-testid="approval-row"][data-approval-id="${id}"]`);
    row?.querySelector<HTMLButtonElement>('[data-testid="review-approval"]')!.click();
    fixture.detectChanges();
    http.expectOne(`/api/approvals/${id}`).flush(loaded);
    await settle(fixture);
    return element;
  }

  async function settle(fixture: ComponentFixture<ApprovalCenterPage>): Promise<void> {
    await fixture.whenStable();
    for (let i = 0; i < 6; i++) await Promise.resolve();
    fixture.detectChanges();
  }

  function typeNote(element: HTMLElement, value: string): void {
    const textarea = element.querySelector<HTMLTextAreaElement>('[data-testid="decision-note"]')!;
    textarea.value = value;
    textarea.dispatchEvent(new Event('input'));
  }

  it('registers the approvals route behind the Approver role guard', () => {
    const shell = routes.find(route => route.path === '' && route.children);
    const approvals = shell?.children?.find(route => route.path === 'approvals');
    expect(approvals).toBeTruthy();
    expect(approvals?.data?.['minRole']).toBe('Approver');
    expect(approvals?.canActivate).toContain(roleGuard);
    expect(typeof approvals?.loadComponent).toBe('function');
  });

  it('shows a loading skeleton and lists pending approvals with risk, status and execution links', async () => {
    const fixture = TestBed.createComponent(ApprovalCenterPage);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.skeleton-table')).not.toBeNull();

    const request = http.expectOne(req => req.url === '/api/approvals');
    expect(request.request.params.get('status')).toBe('Pending');
    request.flush(page([approval(), approval({ id: 'appr-00000002', toolName: 'helpdesk.add_reply', riskLevel: 'WriteMedium', reason: 'Replies require approval.' })], 1, 2));
    await settle(fixture);

    const rows = element.querySelectorAll('[data-testid="approval-row"]');
    expect(rows).toHaveLength(2);
    expect(rows[0].textContent).toContain('billing.issue_refund');
    expect(rows[0].textContent).toContain('WriteHigh');
    expect(rows[0].textContent).toContain('Pending');
    expect(rows[0].textContent).toContain('WriteHigh actions always require human approval.');
    expect(rows[0].querySelector('.risk')?.classList.contains('danger')).toBe(true);
    expect(rows[1].querySelector('.risk')?.classList.contains('warning')).toBe(true);
    expect(rows[0].querySelector('a')?.getAttribute('href')).toBe('/executions/exec-00000001');
    expect(element.querySelector('[data-testid="queue-total"]')?.textContent).toContain('2 approvals');
    expect(element.textContent).toContain('Page 1 of 1');
  });

  it('filters by status and paginates the queue', async () => {
    const fixture = await createAndLoad([approval()], 45);
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) => Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(item => item.textContent?.trim() === label)!;

    expect(button('Previous').disabled).toBe(true);
    expect(button('Next').disabled).toBe(false);
    button('Next').click();
    fixture.detectChanges();
    const second = http.expectOne(req => req.url === '/api/approvals' && req.params.get('Page') === '2');
    expect(second.request.params.get('status')).toBe('Pending');
    second.flush(page([approval({ id: 'appr-00000002', toolName: 'helpdesk.add_reply', riskLevel: 'WriteMedium' })], 2, 45));
    await settle(fixture);
    expect(element.textContent).toContain('Page 2 of 3');
    expect(element.textContent).toContain('helpdesk.add_reply');
    expect(button('Previous').disabled).toBe(false);

    const statusSelect = element.querySelector<HTMLSelectElement>('select[name="status"]')!;
    statusSelect.value = 'Approved';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    const filtered = http.expectOne(req => req.url === '/api/approvals' && req.params.get('status') === 'Approved');
    expect(filtered.request.params.get('Page')).toBe('1');
    filtered.flush(page([approval({ status: 'Approved', decidedByUserId: 'approver-2', decidedAt: '2026-12-25T10:20:00Z' })], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="approval-row"]')?.textContent).toContain('Approved');
    expect(element.querySelector('[data-testid="show-pending"]')).not.toBeNull();

    element.querySelector<HTMLButtonElement>('[data-testid="show-pending"]')!.click();
    fixture.detectChanges();
    const pending = http.expectOne(req => req.url === '/api/approvals' && req.params.get('status') === 'Pending');
    pending.flush(page([approval()], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="show-pending"]')).toBeNull();
    expect(element.querySelector('[data-testid="approval-row"]')?.textContent).toContain('Pending');
  });

  it('opens a drawer with redacted arguments, rationale, policy rules and customer context', async () => {
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);

    const drawer = element.querySelector('[data-testid="approval-drawer"]')!;
    expect(drawer.getAttribute('role')).toBe('dialog');
    expect(drawer.getAttribute('aria-modal')).toBe('true');
    expect(element.querySelector('[data-testid="drawer-title"]')?.textContent).toContain('billing.issue_refund');
    expect(element.querySelector('[data-testid="drawer-risk"]')?.textContent).toContain('WriteHigh');
    expect(element.querySelector('[data-testid="drawer-risk"]')?.classList.contains('danger')).toBe(true);
    expect(element.querySelector('[data-testid="drawer-status"]')?.textContent).toContain('Pending');
    expect(element.querySelector('[data-testid="drawer-rationale"]')?.textContent).toContain('WriteHigh actions always require human approval.');
    expect(element.querySelector('[data-testid="drawer-policy-rules"]')?.textContent).toContain('POL-050');
    expect(element.textContent).toContain('sha256:abcdef1234567890');

    const args = element.querySelector('[data-testid="approval-args"]')?.textContent ?? '';
    expect(args).toContain('[redacted-email]');
    expect(args).not.toContain('gus.silva0@example.test');
    expect(args).toContain('acme-retail-ord-007');
    expect(args).toContain('195');

    const context = element.querySelector('[data-testid="approval-context"]')?.textContent ?? '';
    expect(context).toContain('acme-retail-ord-007');
    expect(context).toContain('Delivered');
    expect(context).toContain('[redacted-email]');
    expect(context).not.toContain('gus.silva0@example.test');

    expect(element.querySelector('[data-testid="drawer-execution-status"]')?.textContent).toContain('AwaitingApproval');
    expect(element.querySelector('[data-testid="drawer-execution-outcome"]')?.textContent).toContain('None');
    expect(element.querySelector('a[href="/tickets/ticket-00000001"]')?.textContent).toContain('Damaged mug in my order');
    const customerCell = Array.from(element.querySelectorAll('dd')).find(node => node.textContent?.includes('[redacted-email]'));
    expect(customerCell).toBeTruthy();
    expect(element.querySelector('[data-testid="approve-approval"]')).not.toBeNull();
    expect(element.querySelector('[data-testid="reject-approval"]')).not.toBeNull();

    drawer.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="approval-drawer"]')).toBeNull();
  });

  it('approves after confirmation with an optional trimmed note and announces the result', async () => {
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);

    element.querySelector<HTMLButtonElement>('[data-testid="approve-approval"]')!.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="confirm-dialog"]')?.getAttribute('role')).toBe('alertdialog');
    expect(element.querySelector('[data-testid="confirm-title"]')?.textContent).toContain('Approve billing.issue_refund?');
    expect(element.querySelector('[data-testid="note-required"]')).toBeNull();

    typeNote(element, '  Looks good  ');
    fixture.detectChanges();
    const confirm = element.querySelector<HTMLButtonElement>('[data-testid="confirm-decision"]')!;
    expect(confirm.disabled).toBe(false);
    confirm.click();
    fixture.detectChanges();

    const post = http.expectOne('/api/approvals/appr-00000001/approve');
    expect(post.request.method).toBe('POST');
    expect(post.request.body).toEqual({ note: 'Looks good' });
    post.flush(approval({ status: 'Approved', decidedByUserId: 'approver-1', decidedAt: '2026-12-25T10:05:00Z', decisionNote: 'Looks good' }));
    await settle(fixture);

    const listRefresh = http.expectOne(req => req.url === '/api/approvals');
    expect(listRefresh.request.params.get('status')).toBe('Pending');
    listRefresh.flush(page([], 1, 0));
    http.expectOne('/api/approvals/appr-00000001').flush(detail({
      status: 'Approved', decidedByUserId: 'approver-1', decidedAt: '2026-12-25T10:05:00Z', decisionNote: 'Looks good',
    }));
    await settle(fixture);

    expect(element.querySelector('[data-testid="confirm-dialog"]')).toBeNull();
    expect(element.querySelector('[data-testid="approve-approval"]')).toBeNull();
    expect(element.querySelector('[data-testid="decision-summary"]')?.textContent).toContain('Approved');
    expect(element.querySelector('[data-testid="drawer-decision-note"]')?.textContent).toContain('Looks good');
    expect(element.querySelector('[data-testid="drawer-status"]')?.textContent).toContain('Approved');
    expect(element.querySelector('[data-testid="live-announcement"]')?.textContent).toContain('Approval approved for billing.issue_refund.');
  });

  it('requires a rejection note, supports cancelling and rejects with the trimmed note', async () => {
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);

    element.querySelector<HTMLButtonElement>('[data-testid="reject-approval"]')!.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="confirm-title"]')?.textContent).toContain('Reject billing.issue_refund?');
    expect(element.querySelector('[data-testid="confirm-decision"]')?.hasAttribute('disabled')).toBe(true);
    expect(element.querySelector('[data-testid="note-required"]')).not.toBeNull();

    element.querySelector<HTMLButtonElement>('[data-testid="cancel-decision"]')!.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="confirm-dialog"]')).toBeNull();

    element.querySelector<HTMLButtonElement>('[data-testid="reject-approval"]')!.click();
    fixture.detectChanges();
    typeNote(element, '    ');
    fixture.detectChanges();
    expect(element.querySelector<HTMLButtonElement>('[data-testid="confirm-decision"]')!.disabled).toBe(true);
    typeNote(element, 'Customer was already refunded');
    fixture.detectChanges();
    const confirm = element.querySelector<HTMLButtonElement>('[data-testid="confirm-decision"]')!;
    expect(confirm.disabled).toBe(false);
    confirm.click();
    fixture.detectChanges();

    const post = http.expectOne('/api/approvals/appr-00000001/reject');
    expect(post.request.method).toBe('POST');
    expect(post.request.body).toEqual({ note: 'Customer was already refunded' });
    post.flush(approval({ status: 'Rejected', decidedByUserId: 'approver-1', decidedAt: '2026-12-25T10:06:00Z', decisionNote: 'Customer was already refunded' }));
    await settle(fixture);

    http.expectOne(req => req.url === '/api/approvals').flush(page([], 1, 0));
    http.expectOne('/api/approvals/appr-00000001').flush(detail({
      status: 'Rejected', decidedByUserId: 'approver-1', decidedAt: '2026-12-25T10:06:00Z', decisionNote: 'Customer was already refunded',
      executionStatus: 'Escalated', executionOutcome: 'Escalated',
    }));
    await settle(fixture);

    expect(element.querySelector('[data-testid="confirm-dialog"]')).toBeNull();
    expect(element.querySelector('[data-testid="drawer-status"]')?.textContent).toContain('Rejected');
    expect(element.querySelector('[data-testid="drawer-decision-note"]')?.textContent).toContain('Customer was already refunded');
    expect(element.querySelector('[data-testid="live-announcement"]')?.textContent).toContain('Approval rejected for billing.issue_refund.');
  });

  it('surfaces a four-eyes conflict from the API inside the confirmation dialog', async () => {
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);

    element.querySelector<HTMLButtonElement>('[data-testid="approve-approval"]')!.click();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('[data-testid="confirm-decision"]')!.click();
    fixture.detectChanges();

    const post = http.expectOne('/api/approvals/appr-00000001/approve');
    expect(post.request.body).toEqual({ note: null });
    post.flush({ title: 'Forbidden', status: 403 }, { status: 403, statusText: 'Forbidden' });
    await settle(fixture);

    expect(element.querySelector('[data-testid="confirm-dialog"]')).not.toBeNull();
    expect(element.querySelector('[data-testid="decision-error"]')?.textContent).toContain('Four-eyes policy requires a different user');
    expect(element.querySelector<HTMLButtonElement>('[data-testid="confirm-decision"]')?.disabled).toBe(false);
  });

  it('hides decision actions for Viewer and Operator roles', async () => {
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);
    expect(element.querySelector('[data-testid="approve-approval"]')).not.toBeNull();

    auth.user.set({ userId: 'viewer-1', tenantId: 'tenant-1', email: 'viewer@acme-retail.test', displayName: 'Vera Viewer', role: 'Viewer' });
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="approve-approval"]')).toBeNull();
    expect(element.querySelector('[data-testid="reject-approval"]')).toBeNull();

    auth.user.set({ userId: 'operator-1', tenantId: 'tenant-1', email: 'operator@acme-retail.test', displayName: 'Owen Operator', role: 'Operator' });
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="approve-approval"]')).toBeNull();
    expect(element.querySelector('[data-testid="reject-approval"]')).toBeNull();
  });

  it('disables decisions when the current approver initiated the execution', async () => {
    auth.user.set({ userId: 'operator-1', tenantId: 'tenant-1', email: 'approver@acme-retail.test', displayName: 'Avery Approver', role: 'Approver' });
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);

    expect(element.querySelector('[data-testid="four-eyes-notice"]')?.textContent).toContain('You initiated this execution');
    const approve = element.querySelector<HTMLButtonElement>('[data-testid="approve-approval"]')!;
    const reject = element.querySelector<HTMLButtonElement>('[data-testid="reject-approval"]')!;
    expect(approve.disabled).toBe(true);
    expect(reject.disabled).toBe(true);
    approve.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="confirm-dialog"]')).toBeNull();
  });

  it('shows an expired approval as non-actionable', async () => {
    const fixture = await createAndLoad([approval({ expired: true })]);
    const element = await openDrawer(fixture, 'appr-00000001', detail({ expired: true }));

    expect(element.querySelector('[data-testid="approval-row"]')?.textContent).toContain('Expired');
    expect(element.querySelector('[data-testid="drawer-status"]')?.textContent).toContain('Expired');
    expect(element.querySelector('[data-testid="expired-notice"]')?.textContent).toContain('expired');
    expect(element.querySelector('[data-testid="approve-approval"]')).toBeNull();
    expect(element.querySelector('[data-testid="reject-approval"]')).toBeNull();
    expect(element.querySelector('[data-testid="decision-summary"]')).toBeNull();
  });

  it('reloads the queue when ApprovalRequested arrives over realtime', async () => {
    auth.token.set('synthetic.jwt.value');
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    await TestBed.inject(ExecutionRealtimeService).connect();

    factory.connection.emit('ApprovalRequested', { approvalId: 'appr-00000002', executionId: 'exec-00000002', toolName: 'helpdesk.add_reply' });
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="live-announcement"]')?.textContent).toContain('New approval requested for helpdesk.add_reply.');

    const refresh = http.expectOne(req => req.url === '/api/approvals' && req.params.get('status') === 'Pending' && req.params.get('Page') === '1');
    refresh.flush(page([approval(), approval({ id: 'appr-00000002', executionId: 'exec-00000002', toolName: 'helpdesk.add_reply', riskLevel: 'WriteMedium' })], 1, 2));
    await settle(fixture);

    const rows = element.querySelectorAll('[data-testid="approval-row"]');
    expect(rows).toHaveLength(2);
    expect(rows[1].textContent).toContain('helpdesk.add_reply');
    expect(element.querySelector('[data-testid="queue-total"]')?.textContent).toContain('2 approvals');
  });

  it('refreshes an open drawer and the queue when ExecutionUpdated arrives', async () => {
    auth.token.set('synthetic.jwt.value');
    const fixture = await createAndLoad();
    const element = await openDrawer(fixture);
    await TestBed.inject(ExecutionRealtimeService).connect();

    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-00000001', status: 'Succeeded', outcome: 'Resolved' });
    fixture.detectChanges();

    expect(element.querySelector('[data-testid="drawer-execution-status"]')?.textContent).toContain('Succeeded');
    expect(element.querySelector('[data-testid="drawer-execution-outcome"]')?.textContent).toContain('Resolved');
    expect(element.querySelector('[data-testid="live-announcement"]')?.textContent).toContain('Execution status changed to Succeeded (Resolved).');

    http.expectOne('/api/approvals/appr-00000001').flush(detail({
      status: 'Approved', decidedByUserId: 'approver-1', decidedAt: '2026-12-25T10:05:00Z', decisionNote: 'Looks good',
      executionStatus: 'Succeeded', executionOutcome: 'Resolved',
    }));
    http.expectOne(req => req.url === '/api/approvals').flush(page([], 1, 0));
    await settle(fixture);

    expect(element.querySelector('[data-testid="drawer-status"]')?.textContent).toContain('Approved');
    expect(element.querySelector('[data-testid="approve-approval"]')).toBeNull();
    expect(element.textContent).toContain('No pending approvals');
  });

  it('shows a retryable error state when the queue fails', async () => {
    const fixture = TestBed.createComponent(ApprovalCenterPage);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    http.expectOne(req => req.url === '/api/approvals').flush({ title: 'Unavailable' }, { status: 503, statusText: 'Service Unavailable' });
    await settle(fixture);
    expect(element.textContent).toContain('Approvals could not be loaded');

    const retry = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Try again')!;
    retry.click();
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/approvals').flush(page([approval()], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="approval-row"]')).not.toBeNull();
  });

  it('shows empty states for pending and filtered queues', async () => {
    const fixture = await createAndLoad([], 0);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('No pending approvals');

    const statusSelect = element.querySelector<HTMLSelectElement>('select[name="status"]')!;
    statusSelect.value = 'Rejected';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/approvals' && req.params.get('status') === 'Rejected').flush(page([], 1, 0));
    await settle(fixture);
    expect(element.textContent).toContain('No approvals match this filter');

    element.querySelector<HTMLButtonElement>('[data-testid="show-pending"]')!.click();
    fixture.detectChanges();
    const pending = http.expectOne(req => req.url === '/api/approvals' && req.params.get('status') === 'Pending');
    pending.flush(page([approval()], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="approval-row"]')).not.toBeNull();
  });

  it('shows a retryable error when approval detail cannot be loaded', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    element.querySelector<HTMLButtonElement>('[data-testid="review-approval"]')!.click();
    fixture.detectChanges();
    http.expectOne('/api/approvals/appr-00000001').flush({ title: 'Not found' }, { status: 404, statusText: 'Not Found' });
    await settle(fixture);
    expect(element.textContent).toContain('Approval details could not be loaded');

    const retry = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Try again')!;
    retry.click();
    fixture.detectChanges();
    http.expectOne('/api/approvals/appr-00000001').flush(detail());
    await settle(fixture);
    expect(element.querySelector('[data-testid="drawer-title"]')?.textContent).toContain('billing.issue_refund');
  });
});

function approval(overrides: Partial<ApprovalResponse> = {}): ApprovalResponse {
  return {
    id: 'appr-00000001', executionId: 'exec-00000001', stepId: 'step-1', toolName: 'billing.issue_refund', riskLevel: 'WriteHigh',
    status: 'Pending', expired: false, requestedAt: '2026-12-25T10:00:00Z', expiresAt: '2026-12-25T10:15:00Z',
    decidedAt: null, decidedByUserId: null, decisionNote: null, argsHash: 'sha256:abcdef1234567890', policyRuleIds: ['POL-050'],
    reason: 'WriteHigh actions always require human approval.',
    proposedArgs: { orderId: 'acme-retail-ord-007', amountUsd: 195, customerEmail: 'gus.silva0@example.test' },
    ...overrides,
  };
}

function detail(overrides: Partial<ApprovalDetailResponse> = {}): ApprovalDetailResponse {
  return {
    ...approval(),
    ticketId: 'ticket-00000001', ticketSubject: 'Damaged mug in my order', ticketStatus: 'Open',
    ticketCategory: 'billing_refund', ticketPriority: 'Normal', ticketCustomerEmail: 'gus.silva0@example.test',
    executionStatus: 'AwaitingApproval', executionOutcome: 'None', executionCorrelationId: 'corr-approval-1234567890',
    initiatedByUserId: 'operator-1',
    customerContext: { orderId: 'acme-retail-ord-007', status: 'Delivered', totalUsd: 195, contactEmail: 'gus.silva0@example.test' },
    ...overrides,
  };
}

function page(items: ApprovalResponse[], pageNumber: number, total: number) {
  return { items, page: pageNumber, pageSize: 20, total };
}
