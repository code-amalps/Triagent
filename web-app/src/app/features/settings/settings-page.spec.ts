import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { TenantResponse } from '../../core/api/generated/models/tenant-response';
import { roleGuard } from '../../core/auth/auth.guard';
import { AuthStore } from '../../core/auth/auth.store';
import { routes } from '../../app.routes';
import { SettingsPage } from './settings-page';

describe('SettingsPage', () => {
  let http: HttpTestingController;
  let auth: AuthStore;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [SettingsPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api')],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthStore);
    auth.user.set({ userId: 'admin-1', tenantId: 'tenant-1', email: 'admin@acme-retail.test', displayName: 'Avery Admin', role: 'Admin' });
  });

  afterEach(() => http.verify());

  async function createAndLoad(tenant: TenantResponse = response()): Promise<ComponentFixture<SettingsPage>> {
    const fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    const request = http.expectOne('/api/tenants/current');
    expect(request.request.method).toBe('GET');
    request.flush(tenant);
    await settle(fixture);
    return fixture;
  }

  async function settle(fixture: ComponentFixture<SettingsPage>): Promise<void> {
    await fixture.whenStable();
    for (let i = 0; i < 6; i++) await Promise.resolve();
    fixture.detectChanges();
  }

  function input(element: HTMLElement, name: string): HTMLInputElement {
    return element.querySelector<HTMLInputElement>(`input[name="${name}"]`)!;
  }

  function setValue(element: HTMLElement, name: string, value: string): void {
    const field = input(element, name);
    field.value = value;
    field.dispatchEvent(new Event('input'));
  }

  function toggle(element: HTMLElement, name: string, checked: boolean): void {
    const field = input(element, name);
    if (field.checked !== checked) field.click();
  }

  function submit(fixture: ComponentFixture<SettingsPage>): void {
    const form = (fixture.nativeElement as HTMLElement).querySelector('form')!;
    form.dispatchEvent(new Event('submit'));
    fixture.detectChanges();
  }

  it('registers the settings route behind the Admin role guard', () => {
    const shell = routes.find(route => route.path === '' && route.children);
    const settings = shell?.children?.find(route => route.path === 'settings');
    expect(settings).toBeTruthy();
    expect(settings?.data?.['minRole']).toBe('Admin');
    expect(settings?.canActivate).toContain(roleGuard);
    expect(typeof settings?.loadComponent).toBe('function');
  });

  it('loads typed tenant settings and explains every safe default inline', async () => {
    const fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.settings-skeleton')).not.toBeNull();
    http.expectOne('/api/tenants/current').flush(response());
    await settle(fixture);

    expect(element.querySelector('.settings-skeleton')).toBeNull();
    expect(input(element, 'tenantName').value).toBe('Acme Retail');
    expect(input(element, 'autoRunOnIntake').checked).toBe(false);
    expect(input(element, 'autoSendReplies').checked).toBe(false);
    expect(input(element, 'autoSendCategories').value).toBe('');
    expect(input(element, 'classifyConfidenceMin').value).toBe('0.6');
    expect(input(element, 'autoSendConfidenceMin').value).toBe('0.85');
    expect(input(element, 'fourEyesRequired').checked).toBe(true);
    expect(input(element, 'approvalTtlHours').value).toBe('24');
    expect(input(element, 'refundMaxAmount').value).toBe('200');
    expect(input(element, 'creditMaxAmount').value).toBe('50');
    expect(input(element, 'refundVelocityMax24H').value).toBe('3');
    const text = element.textContent ?? '';
    expect(text).toContain('Safe default off');
    expect(text).toContain('Safe default on');
    expect(text).toContain('Safe default 0.60');
    expect(text).toContain('Safe default 0.85');
    expect(text).toContain('Safe default 24 hours');
    expect(text).toContain('Safe default 200');
    expect(text).toContain('Safe default 50');
    expect(text).toContain('Safe default 3');
    expect(text).toContain('blocked by policy');
    expect(text).toContain('self-approval');
  });

  it('shows default explanations when stored settings omit values', async () => {
    const fixture = await createAndLoad(response({ settings: {} }));
    const element = fixture.nativeElement as HTMLElement;
    expect(input(element, 'tenantName').value).toBe('Acme Retail');
    expect(input(element, 'classifyConfidenceMin').value).toBe('0.6');
    expect(input(element, 'autoSendConfidenceMin').value).toBe('0.85');
    expect(input(element, 'fourEyesRequired').checked).toBe(true);
    expect(input(element, 'approvalTtlHours').value).toBe('24');
    expect(input(element, 'refundMaxAmount').value).toBe('200');
    expect(input(element, 'creditMaxAmount').value).toBe('50');
    expect(input(element, 'refundVelocityMax24H').value).toBe('3');
  });

  it('validates ranges and category limits on the client without sending a request', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;

    setValue(element, 'tenantName', '   ');
    setValue(element, 'autoSendCategories', `${'x'.repeat(81)}, order_status`);
    setValue(element, 'classifyConfidenceMin', '1.5');
    setValue(element, 'autoSendConfidenceMin', '-0.1');
    setValue(element, 'approvalTtlHours', '1.5');
    setValue(element, 'refundMaxAmount', '0');
    setValue(element, 'creditMaxAmount', '10001');
    setValue(element, 'refundVelocityMax24H', '0');
    submit(fixture);

    http.expectNone('/api/tenants/current');
    const errors = Array.from(element.querySelectorAll('.field-error')).map(node => node.textContent ?? '');
    expect(errors).toHaveLength(8);
    expect(errors.join(' ')).toContain('Enter a tenant name.');
    expect(errors.join(' ')).toContain('Each category must be 80 characters or fewer.');
    expect(errors.join(' ')).toContain('classification threshold between 0 and 1');
    expect(errors.join(' ')).toContain('auto-send threshold between 0 and 1');
    expect(errors.join(' ')).toContain('approval TTL between 1 and 168 whole hours');
    expect(errors.join(' ')).toContain('refund cap between 0.01 and 10000');
    expect(errors.join(' ')).toContain('credit cap between 0.01 and 10000');
    expect(errors.join(' ')).toContain('velocity limit between 1 and 100 whole refunds');
    expect(input(element, 'refundMaxAmount').getAttribute('aria-invalid')).toBe('true');
    expect(element.querySelector('[data-testid="save-success"]')).toBeNull();
    expect(element.querySelector('[data-testid="settings-live"]')?.textContent).toContain('Settings were not saved.');

    setValue(element, 'autoSendCategories', Array.from({ length: 51 }, (_, index) => `cat_${index}`).join(','));
    submit(fixture);
    http.expectNone('/api/tenants/current');
    expect(element.querySelectorAll('.field-error').length).toBe(8);
    expect(element.textContent).toContain('List 50 categories or fewer.');
  });

  it('saves trimmed settings with parsed categories and applies the typed response', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;

    setValue(element, 'tenantName', '  Acme Support  ');
    toggle(element, 'autoSendReplies', true);
    toggle(element, 'autoRunOnIntake', true);
    setValue(element, 'autoSendCategories', ' order_status, billing_refund, order_status ,, ');
    setValue(element, 'classifyConfidenceMin', '0.72');
    setValue(element, 'autoSendConfidenceMin', '0.91');
    toggle(element, 'fourEyesRequired', false);
    setValue(element, 'approvalTtlHours', '48');
    setValue(element, 'refundMaxAmount', '300.5');
    setValue(element, 'creditMaxAmount', '75');
    setValue(element, 'refundVelocityMax24H', '5');
    submit(fixture);

    const put = http.expectOne('/api/tenants/current');
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual({
      name: 'Acme Support',
      settings: {
        autoRunOnIntake: true,
        autoSendReplies: true,
        autoSendCategories: ['order_status', 'billing_refund'],
        classifyConfidenceMin: 0.72,
        autoSendConfidenceMin: 0.91,
        fourEyesRequired: false,
        approvalTtlHours: 48,
        refundMaxAmount: 300.5,
        creditMaxAmount: 75,
        refundVelocityMax24H: 5,
      },
    });

    put.flush(response({
      name: 'Acme Support',
      settings: {
        autoRunOnIntake: true,
        autoSendReplies: true,
        autoSendCategories: ['order_status', 'billing_refund'],
        classifyConfidenceMin: 0.72,
        autoSendConfidenceMin: 0.91,
        fourEyesRequired: false,
        approvalTtlHours: 48,
        refundMaxAmount: 300.5,
        creditMaxAmount: 75,
        refundVelocityMax24H: 5,
      },
    }));
    await settle(fixture);

    expect(element.querySelector('[data-testid="save-success"]')?.textContent).toContain('Settings saved.');
    expect(element.querySelector('[data-testid="save-error"]')).toBeNull();
    expect(element.querySelector('[data-testid="settings-live"]')?.textContent).toContain('Tenant settings saved.');
    expect(input(element, 'tenantName').value).toBe('Acme Support');
    expect(input(element, 'autoSendCategories').value).toBe('order_status, billing_refund');
    expect(input(element, 'fourEyesRequired').checked).toBe(false);
    expect(input(element, 'approvalTtlHours').value).toBe('48');

    const discard = element.querySelector<HTMLButtonElement>('[data-testid="discard-settings"]')!;
    setValue(element, 'tenantName', 'Unsaved Name');
    await settle(fixture);
    discard.click();
    await settle(fixture);
    expect(input(element, 'tenantName').value).toBe('Acme Support');
    expect(element.querySelector('[data-testid="settings-live"]')?.textContent).toContain('Unsaved changes discarded.');
  });

  it('reports a forbidden save and leaves the entered values intact', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    setValue(element, 'tenantName', 'Attempted Change');
    submit(fixture);

    const put = http.expectOne('/api/tenants/current');
    expect(put.request.method).toBe('PUT');
    put.flush({ title: 'Forbidden' }, { status: 403, statusText: 'Forbidden' });
    await settle(fixture);

    expect(element.querySelector('[data-testid="save-success"]')).toBeNull();
    expect(element.querySelector('[data-testid="save-error"]')?.textContent).toContain('Only an Admin can change tenant settings.');
    expect(element.querySelector('[data-testid="settings-live"]')?.textContent).toContain('could not be saved.');
    expect(input(element, 'tenantName').value).toBe('Attempted Change');
  });

  it('reports a server validation error when a save is rejected with 400', async () => {
    const fixture = await createAndLoad();
    const element = fixture.nativeElement as HTMLElement;
    submit(fixture);

    const put = http.expectOne('/api/tenants/current');
    put.flush({ title: 'Bad Request' }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);

    expect(element.querySelector('[data-testid="save-error"]')?.textContent).toContain('rejected by the server');
  });

  it('shows an error state with retry when loading fails', async () => {
    const fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    http.expectOne('/api/tenants/current').flush({ title: 'Error' }, { status: 500, statusText: 'Server Error' });
    await settle(fixture);

    expect(element.textContent).toContain('Tenant settings could not be loaded');
    expect(element.querySelector('form')).toBeNull();
    const retry = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(button => button.textContent?.trim() === 'Try again')!;
    retry.click();
    fixture.detectChanges();
    http.expectOne('/api/tenants/current').flush(response());
    await settle(fixture);

    expect(element.querySelector('form')).not.toBeNull();
    expect(input(element, 'tenantName').value).toBe('Acme Retail');
  });

  it('denies non-Admin roles as defense in depth and never requests settings', async () => {
    auth.user.set({ userId: 'operator-1', tenantId: 'tenant-1', email: 'operator@acme-retail.test', displayName: 'Owen Operator', role: 'Operator' });
    const fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    await settle(fixture);

    const element = fixture.nativeElement as HTMLElement;
    http.expectNone('/api/tenants/current');
    expect(element.querySelector('[data-testid="settings-denied"]')).not.toBeNull();
    expect(element.textContent).toContain('Admin access required');
    expect(element.querySelector('form')).toBeNull();
  });
});

function response(overrides: Partial<TenantResponse> = {}): TenantResponse {
  return {
    id: '2f4c6c1e-7e0d-4d61-9c47-8f0f5f1a2b3c',
    name: 'Acme Retail',
    slug: 'acme-retail',
    settings: {
      autoRunOnIntake: false,
      autoSendReplies: false,
      autoSendCategories: [],
      classifyConfidenceMin: 0.6,
      autoSendConfidenceMin: 0.85,
      fourEyesRequired: true,
      approvalTtlHours: 24,
      refundMaxAmount: 200,
      creditMaxAmount: 50,
      refundVelocityMax24H: 3,
    },
    createdAt: '2026-12-25T09:00:00Z',
    ...overrides,
  };
}
