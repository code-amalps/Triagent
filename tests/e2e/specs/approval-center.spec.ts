import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

const apiUrl = (process.env['E2E_API_URL'] ?? 'http://localhost:5080').replace(/\/$/, '');
const mockUrl = (process.env['E2E_MOCK_URL'] ?? 'http://localhost:5090').replace(/\/$/, '');
const tenant = 'acme-retail';
const demoPassword = 'Demo!12345';
const connectorKind = { crm: 'CRM', billing: 'Billing', helpdesk: 'Helpdesk', email: 'Email' } as const;

interface TicketSetup {
  readonly ticketId: string;
  readonly subject: string;
}

test.describe('approval center UI smoke @smoke', () => {
  test('approves a refund and reply from the queue and follows the execution to completion', async ({ page, request }) => {
    // Reset the synthetic mock-systems data first so a previous run's refunded order cannot change
    // this scenario, and keep the rate-limited UI login count low within one test.
    await resetMockState(request);
    const setup = await prepareRefundTicket(request);
    await resetMockFaults(request);

    try {
      await signIn(page, `operator@${tenant}.test`);
      await page.getByRole('link', { name: 'Tickets', exact: true }).click();
      await page.waitForURL('**/tickets');
      await page.getByRole('link', { name: setup.subject, exact: true }).click();
      await page.waitForURL(`**/tickets/${setup.ticketId}`);

      const runButton = page.locator('[data-testid="run-agent"]');
      await expect(runButton).toBeEnabled();
      await runButton.click();
      await page.waitForURL(/\/executions\/[0-9a-f-]{36}$/);
      const executionId = page.url().split('/').pop()!;
      expect(executionId).toMatch(/^[0-9a-f-]{36}$/);

      await expect(page.locator('.title-row')).toContainText('AwaitingApproval');
      const correlationId = (await page.locator('[data-testid="correlation-id"]').innerText()).trim();
      expect(correlationId.length).toBeGreaterThanOrEqual(16);

      // Operators do not see the role-aware Approvals link and cannot open the route.
      await expect(page.getByRole('link', { name: 'Approvals', exact: true })).toHaveCount(0);
      await navigateInApp(page, '/approvals');
      await page.waitForURL('**/dashboard');

      await page.getByRole('button', { name: 'Sign out' }).click();
      await page.waitForURL('**/login');

      await signIn(page, `approver@${tenant}.test`);
      await page.getByRole('link', { name: 'Approvals', exact: true }).click();
      await page.waitForURL('**/approvals');
      await expect(page.locator('.live-label')).toContainText('Live updates connected');
      await expect(page.locator('select[name="status"]')).toHaveValue('Pending');

      const rowsForExecution = page.locator('[data-testid="approval-row"]', {
        has: page.locator(`a[href="/executions/${executionId}"]`),
      });
      const refundRow = rowsForExecution.filter({ hasText: 'billing.issue_refund' });
      await expect(refundRow).toBeVisible();
      await expect(refundRow).toContainText('WriteHigh');
      await expect(refundRow).toContainText('Pending');
      await refundRow.locator('[data-testid="review-approval"]').click();

      const drawer = page.locator('[data-testid="approval-drawer"]');
      await expect(drawer).toBeVisible();
      await expect(page.locator('[data-testid="drawer-title"]')).toHaveText('billing.issue_refund');
      await expect(page.locator('[data-testid="drawer-risk"]')).toHaveText('WriteHigh');
      await expect(page.locator('[data-testid="drawer-status"]')).toContainText('Pending');
      await expect(page.locator('[data-testid="drawer-policy-rules"]')).toContainText('POL-050');
      await expect(page.locator('[data-testid="approval-args"]')).toContainText('acme-retail-ord-007');
      await expect(page.locator('[data-testid="approval-args"]')).toContainText('195');
      await expect(page.locator('[data-testid="approval-args"]')).toContainText('damaged');
      await expect(page.locator('[data-testid="approval-context"]')).toContainText('[redacted-email]');
      await expect(page.locator('[data-testid="approval-context"]')).toContainText('acme-retail-ord-007');
      await expect(drawer).not.toContainText('gus.silva0@example.test');
      await expect(page.getByRole('link', { name: setup.subject })).toBeVisible();

      await page.locator('[data-testid="approve-approval"]').click();
      await expect(page.locator('[data-testid="confirm-dialog"]')).toBeVisible();
      await expect(page.locator('[data-testid="confirm-title"]')).toContainText('Approve billing.issue_refund?');
      await page.locator('[data-testid="decision-note"]').fill('Verified damaged mug refund in E2E');
      await page.locator('[data-testid="confirm-decision"]').click();
      await expect(page.locator('[data-testid="confirm-dialog"]')).toHaveCount(0);
      await expect(page.locator('[data-testid="drawer-status"]')).toContainText('Approved');
      await expect(page.locator('[data-testid="drawer-decision-note"]')).toHaveText('Verified damaged mug refund in E2E');
      await expect(page.locator('[data-testid="approve-approval"]')).toHaveCount(0);
      await expect(page.locator('[data-testid="live-announcement"]')).toContainText('Approval approved for billing.issue_refund.');

      // The refund is applied once in mock billing while the reply waits for its own approval.
      await expect.poll(async () => {
        const response = await request.get(`${mockUrl}/api/${tenant}/billing/orders/acme-retail-ord-007`);
        if (response.status() !== 200) return null;
        const order = await response.json() as { refunded?: number };
        return order.refunded;
      }, { timeout: 30_000 }).toBe(195);

      await page.locator('[data-testid="close-drawer"]').click();
      await expect(drawer).toHaveCount(0);
      const replyRow = rowsForExecution.filter({ hasText: 'helpdesk.add_reply' });
      await expect(replyRow).toBeVisible({ timeout: 30_000 });
      await replyRow.locator('[data-testid="review-approval"]').click();
      await expect(page.locator('[data-testid="drawer-title"]')).toHaveText('helpdesk.add_reply');
      await expect(page.locator('[data-testid="drawer-policy-rules"]')).toContainText('POL-051');
      await expect(page.locator('[data-testid="approval-context"]')).toContainText('[redacted-email]');
      await expect(drawer).not.toContainText('gus.silva0@example.test');

      await page.locator('[data-testid="approve-approval"]').click();
      await expect(page.locator('[data-testid="confirm-dialog"]')).toBeVisible();
      await page.locator('[data-testid="confirm-decision"]').click();
      await expect(page.locator('[data-testid="confirm-dialog"]')).toHaveCount(0);
      await expect(page.locator('[data-testid="drawer-status"]')).toContainText('Approved');

      await expect(page.locator('[data-testid="drawer-execution-status"]')).toContainText('Succeeded', { timeout: 30_000 });
      await expect(page.locator('[data-testid="drawer-execution-outcome"]')).toContainText('Resolved');

      const orderResponse = await request.get(`${mockUrl}/api/${tenant}/billing/orders/acme-retail-ord-007`);
      expect(orderResponse.status()).toBe(200);
      const order = await orderResponse.json() as { refunded?: number };
      expect(order.refunded).toBe(195);

      await page.locator('[data-testid="close-drawer"]').click();
      await expect(drawer).toHaveCount(0);
      await expect(rowsForExecution).toHaveCount(0);

      // The finished timeline and its audit trail share the same correlation id.
      await page.getByRole('link', { name: 'Executions', exact: true }).click();
      await page.waitForURL('**/executions');
      await page.locator(`a[data-testid="execution-link"][href="/executions/${executionId}"]`).click();
      await page.waitForURL(`**/executions/${executionId}`);
      await expect(page.locator('[data-testid="correlation-id"]')).toHaveText(correlationId);
      await expect(page.locator('.title-row')).toContainText('Succeeded');
      await page.getByRole('tab', { name: /Audit/ }).click();
      const audit = page.locator('[data-testid="audit-table"]');
      await expect(audit).toContainText('approval.approved');
      const auditRows = audit.locator('tbody tr');
      const auditCount = await auditRows.count();
      expect(auditCount).toBeGreaterThan(3);
      for (let index = 0; index < auditCount; index++) {
        await expect(auditRows.nth(index)).toContainText(correlationId);
      }
    } finally {
      await resetMockState(request);
      await resetMockFaults(request);
    }
  });
});

async function signIn(page: Page, email: string): Promise<void> {
  await page.goto('/login');
  await page.locator('input[formcontrolname="tenantSlug"]').fill(tenant);
  await page.locator('input[formcontrolname="email"]').fill(email);
  await page.locator('input[formcontrolname="password"]').fill(demoPassword);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL('**/dashboard');
}

// The session token is intentionally kept in memory only, so route-guard checks must use
// client-side router navigation rather than a full page reload (which would land on /login).
async function navigateInApp(page: Page, path: string): Promise<void> {
  await page.evaluate(target => {
    window.history.pushState({}, '', target);
    window.dispatchEvent(new PopStateEvent('popstate'));
  }, path);
}

async function login(request: APIRequestContext, email: string): Promise<string> {
  const response = await request.post(`${apiUrl}/auth/login`, {
    data: { tenantSlug: tenant, email, password: demoPassword },
  });
  expect(response.status(), `login ${email}`).toBe(200);
  const body = await response.json() as { accessToken?: string };
  expect(body.accessToken).toBeTruthy();
  return body.accessToken!;
}

async function ensureConnectors(request: APIRequestContext, token: string): Promise<void> {
  const headers = { Authorization: `Bearer ${token}` };
  const list = await request.get(`${apiUrl}/connectors`, { headers });
  expect(list.status()).toBe(200);
  const existing = await list.json() as Array<{ id: string; kind: string; name: string; baseUrl: string; authType: string }>;
  for (const [kind, label] of Object.entries(connectorKind)) {
    const match = existing.find(connector => connector.kind === kind);
    if (match?.baseUrl === 'http://mock-systems:8080' && match.authType === 'none') continue;
    if (match) {
      const updated = await request.put(`${apiUrl}/connectors/${match.id}`, {
        headers,
        data: { name: match.name || `${label} (mock)`, baseUrl: 'http://mock-systems:8080', authType: 'none' },
      });
      expect(updated.status(), `update connector ${kind}`).toBe(200);
      continue;
    }
    const created = await request.post(`${apiUrl}/connectors`, {
      headers,
      data: { kind, name: `${label} (mock)`, baseUrl: 'http://mock-systems:8080', authType: 'none' },
    });
    expect(created.status(), `create connector ${kind}`).toBe(201);
  }
}

async function prepareRefundTicket(request: APIRequestContext): Promise<TicketSetup> {
  const adminToken = await login(request, `admin@${tenant}.test`);
  await ensureConnectors(request, adminToken);

  const suffix = `${Date.now()}-${Math.floor(Math.random() * 1_000_000)}`;
  const subject = `Damaged mug in my order (E2E ${suffix})`;
  const body = 'The mug in my order arrived damaged. Please refund the full amount to my card.';
  const customerEmail = 'gus.silva0@example.test';

  const imported = await request.post(`${mockUrl}/api/${tenant}/helpdesk/tickets`, {
    data: { externalId: `E2E-REF-${suffix}`, customerEmail, subject },
  });
  expect(imported.status(), 'import mock helpdesk ticket').toBe(200);
  const mockTicket = await imported.json() as { id: string };
  expect(mockTicket.id).toBeTruthy();

  const created = await request.post(`${apiUrl}/tickets`, {
    headers: { Authorization: `Bearer ${adminToken}` },
    data: { externalId: mockTicket.id, subject, body, customerEmail, priority: 'Normal' },
  });
  expect(created.status(), 'create triagent ticket').toBe(201);
  const ticket = await created.json() as { id: string };
  expect(ticket.id).toBeTruthy();

  return { ticketId: ticket.id, subject };
}

async function resetMockFaults(request: APIRequestContext): Promise<void> {
  const response = await request.post(`${mockUrl}/admin/faults`, { data: { latencyMs: 0, errorRate: 0, outage: false } });
  expect(response.status(), 'reset mock faults').toBe(200);
}

async function resetMockState(request: APIRequestContext): Promise<void> {
  const response = await request.post(`${mockUrl}/admin/reset`);
  expect(response.status(), 'reset mock state').toBe(200);
}
