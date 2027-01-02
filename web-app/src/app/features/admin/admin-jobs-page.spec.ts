import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { AdminJobResponse } from '../../core/api/generated/models/admin-job-response';
import { roleGuard } from '../../core/auth/auth.guard';
import { AuthStore } from '../../core/auth/auth.store';
import { routes } from '../../app.routes';
import { AdminJobsPage } from './admin-jobs-page';

describe('AdminJobsPage', () => {
  let http: HttpTestingController;
  let auth: AuthStore;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AdminJobsPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api'), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthStore);
    auth.user.set({ userId: 'admin-1', tenantId: 'tenant-1', email: 'admin@acme-retail.test', displayName: 'Avery Admin', role: 'Admin' });
  });

  afterEach(() => http.verify());

  async function createAndLoad(items: AdminJobResponse[] = [job()], total = items.length): Promise<ComponentFixture<AdminJobsPage>> {
    const fixture = TestBed.createComponent(AdminJobsPage);
    fixture.detectChanges();
    const request = http.expectOne(req => req.url === '/api/admin/jobs');
    expect(request.request.params.get('status')).toBeNull();
    expect(request.request.params.get('Page')).toBe('1');
    expect(request.request.params.get('PageSize')).toBe('20');
    request.flush(page(items, 1, total));
    await settle(fixture);
    return fixture;
  }

  async function settle(fixture: ComponentFixture<AdminJobsPage>): Promise<void> {
    await fixture.whenStable();
    for (let i = 0; i < 8; i++) await Promise.resolve();
    fixture.detectChanges();
  }

  it('registers the admin jobs route behind the Admin role guard', () => {
    const shell = routes.find(route => route.path === '' && route.children);
    const jobs = shell?.children?.find(route => route.path === 'admin/jobs');
    expect(jobs).toBeTruthy();
    expect(jobs?.data?.['minRole']).toBe('Admin');
    expect(jobs?.canActivate).toContain(roleGuard);
    expect(typeof jobs?.loadComponent).toBe('function');
  });

  it('shows a loading skeleton and lists jobs with status, attempts, replays, last error and execution links', async () => {
    const fixture = TestBed.createComponent(AdminJobsPage);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.skeleton-table')).not.toBeNull();

    const request = http.expectOne(req => req.url === '/api/admin/jobs');
    request.flush(page([
      job(),
      job({ id: 'job-00000002', status: 'Succeeded', attempts: 1, lastError: null, deadLetteredAt: null, executionId: null }),
    ], 1, 2));
    await settle(fixture);

    const rows = element.querySelectorAll('[data-testid="job-row"]');
    expect(rows.length).toBe(2);
    const first = rows[0] as HTMLElement;
    expect(first.querySelector('[data-testid="job-status"]')?.textContent).toContain('DeadLetter');
    expect(first.querySelector('[data-testid="job-attempts"]')?.textContent).toContain('3 / 5');
    expect(first.querySelector('[data-testid="job-replays"]')?.textContent).toContain('0 / 3');
    expect(first.querySelector('[data-testid="job-last-error"]')?.textContent).toContain('HandlerFailed');
    expect(first.querySelector('[data-testid="job-execution-link"]')?.getAttribute('href')).toContain('/executions/exec-00000001');
    expect(element.querySelector('[data-testid="jobs-total"]')?.textContent).toContain('2 jobs');

    const succeeded = rows[1] as HTMLElement;
    expect(succeeded.querySelector('[data-testid="replay-job"]')).toBeNull();
    expect(succeeded.querySelector('[data-testid="job-execution-link"]')).toBeNull();
  });

  it('filters by status including DeadLetter and clears the filter', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;

    const statusSelect = element.querySelector<HTMLSelectElement>('[data-testid="job-status-filter"]')!;
    statusSelect.value = 'DeadLetter';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    const filtered = http.expectOne(req => req.url === '/api/admin/jobs' && req.params.get('status') === 'DeadLetter');
    expect(filtered.request.params.get('Page')).toBe('1');
    filtered.flush(page([job()], 1, 1));
    await settle(fixture);
    expect(element.querySelectorAll('[data-testid="job-row"]').length).toBe(1);

    statusSelect.value = 'Failed';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/jobs' && req.params.get('status') === 'Failed').flush(page([], 1, 0));
    await settle(fixture);
    expect(element.textContent).toContain('No jobs match this filter');

    element.querySelector<HTMLButtonElement>('[data-testid="clear-job-filter"]')!.click();
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/jobs' && req.params.get('status') === null).flush(page([job()], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="job-row"]')).not.toBeNull();
  });

  it('shows a DeadLetter empty state and a retryable error state', async () => {
    const fixture = await createAndLoad([], 0);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('No jobs match this filter');

    const statusSelect = element.querySelector<HTMLSelectElement>('[data-testid="job-status-filter"]')!;
    statusSelect.value = 'DeadLetter';
    statusSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/jobs' && req.params.get('status') === 'DeadLetter').flush(page([], 1, 0));
    await settle(fixture);
    expect(element.textContent).toContain('No dead-letter jobs');

    element.querySelector<HTMLButtonElement>('button[data-testid="clear-job-filter"]')!.click();
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/jobs').flush({ title: 'Unavailable' }, { status: 503, statusText: 'Service Unavailable' });
    await settle(fixture);
    expect(element.textContent).toContain('Jobs could not be loaded');

    const retry = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Try again')!;
    retry.click();
    fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/jobs').flush(page([job()], 1, 1));
    await settle(fixture);
    expect(element.querySelector('[data-testid="job-row"]')).not.toBeNull();
  });

  it('replays a DeadLetter job after confirmation and announces the result', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;

    element.querySelector<HTMLButtonElement>('[data-testid="replay-job"]')!.click();
    fixture.detectChanges();
    const dialog = element.querySelector<HTMLElement>('[data-testid="replay-dialog"]')!;
    expect(dialog).not.toBeNull();
    expect(dialog.querySelector('[data-testid="replay-dialog-status"]')?.textContent).toContain('DeadLetter');
    expect(dialog.querySelector('[data-testid="replay-dialog-error"]')?.textContent).toContain('HandlerFailed');

    element.querySelector<HTMLButtonElement>('[data-testid="cancel-replay"]')!.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="replay-dialog"]')).toBeNull();

    element.querySelector<HTMLButtonElement>('[data-testid="replay-job"]')!.click();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('[data-testid="confirm-replay"]')!.click();
    fixture.detectChanges();
    const post = http.expectOne('/api/admin/jobs/job-00000001/replay');
    expect(post.request.method).toBe('POST');
    post.flush(job({ status: 'Queued', attempts: 0, replayCount: 1, deadLetteredAt: null, lastReplayAt: '2027-01-02T10:00:00Z' }));
    for (let i = 0; i < 4; i++) await Promise.resolve();
    http.expectOne(req => req.url === '/api/admin/jobs').flush(page([job({ status: 'Queued', attempts: 0, replayCount: 1, deadLetteredAt: null, lastReplayAt: '2027-01-02T10:00:00Z' })], 1, 1));
    await settle(fixture);

    expect(element.querySelector('[data-testid="replay-dialog"]')).toBeNull();
    expect(element.querySelector('[data-testid="job-status"]')?.textContent).toContain('Queued');
    expect(element.querySelector('[data-testid="job-replays"]')?.textContent).toContain('1 / 3');
    expect(element.querySelector('[data-testid="jobs-announcement"]')?.textContent).toContain('replayed');
  });

  it('keeps the dialog open and shows the server reason when replay is rejected', async () => {
    const fixture = await createAndLoad([job({ replayCount: 2, maxReplays: 3 })]);
    const element = fixture.nativeElement as HTMLElement;

    element.querySelector<HTMLButtonElement>('[data-testid="replay-job"]')!.click();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('[data-testid="confirm-replay"]')!.click();
    fixture.detectChanges();
    http.expectOne('/api/admin/jobs/job-00000001/replay').flush(
      { title: 'Conflict', detail: 'The job has reached its maximum number of replays.' },
      { status: 409, statusText: 'Conflict' });
    await settle(fixture);

    expect(element.querySelector('[data-testid="replay-dialog"]')).not.toBeNull();
    expect(element.querySelector('[data-testid="replay-error"]')?.textContent).toContain('maximum number of replays');
  });

  it('disables replay when the job has reached its replay limit', async () => {
    const fixture = await createAndLoad([job({ replayCount: 3, maxReplays: 3 })]);
    const element = fixture.nativeElement as HTMLElement;
    const button = element.querySelector<HTMLButtonElement>('[data-testid="replay-job"]')!;
    expect(button).not.toBeNull();
    expect(button.disabled).toBe(true);

    button.click();
    fixture.detectChanges();
    expect(element.querySelector('[data-testid="replay-dialog"]')).toBeNull();
  });

  it('paginates through jobs', async () => {
    const fixture = await createAndLoad([job()], 45);
    const element = fixture.nativeElement as HTMLElement;
    const next = Array.from(element.querySelectorAll<HTMLButtonElement>('.pager button')).find(button => button.textContent?.trim() === 'Next')!;
    expect(next.disabled).toBe(false);
    next.click();
    fixture.detectChanges();
    const second = http.expectOne(req => req.url === '/api/admin/jobs' && req.params.get('Page') === '2');
    second.flush(page([job({ id: 'job-00000021' })], 2, 45));
    await settle(fixture);
    expect(element.textContent).toContain('Page 2 of 3');
    expect(element.querySelectorAll('[data-testid="job-row"]').length).toBe(1);
  });
});

function job(overrides: Partial<AdminJobResponse> = {}): AdminJobResponse {
  return {
    id: 'job-00000001', type: 'RunExecution', status: 'DeadLetter', executionId: 'exec-00000001',
    correlationId: 'corr-job-1234567890abcdef', attempts: 3, maxAttempts: 5, replayCount: 0, maxReplays: 3,
    runAfter: '2026-12-25T10:00:00Z', createdAt: '2026-12-25T09:59:00Z', completedAt: null,
    deadLetteredAt: '2026-12-25T10:03:00Z', lastReplayAt: null, lockedUntil: null, lastError: 'HandlerFailed',
    ...overrides,
  };
}

function page(items: AdminJobResponse[], pageNumber: number, total: number) {
  return { items, page: pageNumber, pageSize: 20, total };
}
