import { expect, test, type APIRequestContext } from '@playwright/test';

const apiUrl = (process.env['E2E_API_URL'] ?? 'http://localhost:5080').replace(/\/$/, '');
const mockUrl = (process.env['E2E_MOCK_URL'] ?? 'http://localhost:5090').replace(/\/$/, '');
const tenant = 'acme-retail';
const demoPassword = 'Demo!12345';
const connectorKind = { crm: 'CRM', billing: 'Billing', helpdesk: 'Helpdesk', email: 'Email' } as const;

interface TicketSetup {
  readonly ticketId: string;
  readonly externalId: string;
  readonly subject: string;
}

test.describe('execution UI smoke @smoke', () => {
  test('runs an order-status ticket from ticket detail and shows the live timeline', async ({ page, request }) => {
    const setup = await prepareOrderStatusTicket(request);
    await resetMockFaults(request);

    try {
      // Small synthetic latency keeps the execution in-flight long enough for the timeline
      // to demonstrate live status updates; it does not change the final state.
      await setMockLatency(request, 250);

      await page.goto('/login');
      await page.locator('input[formcontrolname="tenantSlug"]').fill(tenant);
      await page.locator('input[formcontrolname="email"]').fill(`operator@${tenant}.test`);
      await page.locator('input[formcontrolname="password"]').fill(demoPassword);
      await page.getByRole('button', { name: 'Sign in' }).click();
      await page.waitForURL('**/dashboard');

      await page.getByRole('link', { name: 'Tickets', exact: true }).click();
      await page.waitForURL('**/tickets');
      const ticketRow = page.locator('tr', { hasText: setup.subject });
      await expect(ticketRow.getByRole('button', { name: 'Run agent' })).toBeVisible();
      const ticketLink = page.getByRole('link', { name: setup.subject, exact: true });
      await expect(ticketLink).toBeVisible();
      await ticketLink.click();
      await page.waitForURL(`**/tickets/${setup.ticketId}`);

      await expect(page.getByRole('heading', { name: setup.subject })).toBeVisible();
      const runButton = page.locator('[data-testid="run-agent"]');
      await expect(runButton).toBeEnabled();
      await expect(runButton).toHaveText('Run agent');
      await runButton.click();

      await page.waitForURL(/\/executions\/[0-9a-f-]{36}$/);
      const executionId = page.url().split('/').pop()!;
      expect(executionId).toMatch(/^[0-9a-f-]{36}$/);

      // The SignalR connection is established by the shell and drives live status updates.
      await expect(page.locator('.live-label')).toContainText('Live updates connected');
      await expect(page.locator('.title-row')).toContainText('AwaitingApproval');
      await expect(page.locator('[data-testid="live-status"]')).toContainText('AwaitingApproval (None)');

      const steps = page.locator('[data-testid="timeline-step"]');
      await expect(steps).toHaveCount(10);
      await expect(steps.nth(0)).toContainText('Classify');
      await expect(steps.nth(0)).toContainText('Succeeded');
      await expect(steps.nth(6)).toContainText('ToolCall');
      await expect(steps.nth(6)).toContainText('Succeeded');

      // Expand the lookup step and confirm the redacted view masks the customer email.
      const lookupStep = steps.nth(2);
      await lookupStep.locator('summary').click();
      await expect(lookupStep.locator('[data-testid="step-output"]')).toContainText('[redacted-email]');
      await expect(lookupStep.locator('[data-testid="step-output"]')).not.toContainText('ana.silva0@example.test');
      await expect(lookupStep.locator('[data-testid="step-output"]')).toContainText('acme-retail-ord-001');

      const correlationId = (await page.locator('[data-testid="correlation-id"]').innerText()).trim();
      expect(correlationId.length).toBeGreaterThanOrEqual(16);
      await page.locator('[data-testid="copy-correlation"]').click();
      await expect(page.locator('[data-testid="copy-correlation"]')).toHaveText('Copied');

      await page.getByRole('tab', { name: /LLM calls/ }).click();
      await expect(page.locator('[data-testid="llm-table"]')).toContainText('HeuristicMock');

      await page.getByRole('tab', { name: /Approvals/ }).click();
      const approval = page.locator('[data-testid="approval-card"]');
      await expect(approval).toHaveCount(1);
      await expect(approval).toContainText('helpdesk.add_reply');
      await expect(approval).toContainText('Pending');

      await page.getByRole('tab', { name: /Audit/ }).click();
      const audit = page.locator('[data-testid="audit-table"]');
      await expect(audit).toContainText('execution.created');
      await expect(audit).toContainText(correlationId);

      // Executions list links back to the same live execution.
      await page.getByRole('link', { name: 'Executions', exact: true }).click();
      await page.waitForURL('**/executions');
      await expect(page.locator(`a[data-testid="execution-link"][href="/executions/${executionId}"]`)).toBeVisible();
    } finally {
      await resetMockFaults(request);
    }
  });
});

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

async function prepareOrderStatusTicket(request: APIRequestContext): Promise<TicketSetup> {
  const adminToken = await login(request, `admin@${tenant}.test`);
  await ensureConnectors(request, adminToken);

  const suffix = `${Date.now()}-${Math.floor(Math.random() * 1_000_000)}`;
  const subject = `Where is my order? (E2E ${suffix})`;
  const customerEmail = 'ana.silva0@example.test';

  const imported = await request.post(`${mockUrl}/api/${tenant}/helpdesk/tickets`, {
    data: { externalId: `E2E-ORD-${suffix}`, customerEmail, subject },
  });
  expect(imported.status(), 'import mock helpdesk ticket').toBe(200);
  const mockTicket = await imported.json() as { id: string };
  expect(mockTicket.id).toBeTruthy();

  const created = await request.post(`${apiUrl}/tickets`, {
    headers: { Authorization: `Bearer ${adminToken}` },
    data: {
      externalId: mockTicket.id,
      subject,
      body: 'Hi, where is my order? It has not arrived yet and I would like a status update.',
      customerEmail,
      priority: 'Normal',
    },
  });
  expect(created.status(), 'create triagent ticket').toBe(201);
  const ticket = await created.json() as { id: string; externalId: string };
  expect(ticket.id).toBeTruthy();

  return { ticketId: ticket.id, externalId: ticket.externalId, subject };
}

async function setMockLatency(request: APIRequestContext, latencyMs: number): Promise<void> {
  const response = await request.post(`${mockUrl}/admin/faults`, { data: { latencyMs, errorRate: 0, outage: false } });
  expect(response.status(), 'set mock faults').toBe(200);
}

async function resetMockFaults(request: APIRequestContext): Promise<void> {
  await setMockLatency(request, 0);
}
