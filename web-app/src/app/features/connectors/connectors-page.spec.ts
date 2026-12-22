import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideApiConfiguration } from '../../core/api/generated/api-configuration';
import { AuthStore } from '../../core/auth/auth.store';
import { ConnectorResponse } from '../../core/api/generated/models/connector-response';
import { ConnectorsPage } from './connectors-page';

describe('ConnectorsPage', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ConnectorsPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideApiConfiguration('/api')],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthStore).user.set({ role: 'Admin', displayName: 'Demo Admin', email: 'admin@acme-retail.test', tenantId: 'tenant-a', userId: 'user-a' });
  });

  afterEach(() => http.verify());

  it('lists connector health without showing a credential value', async () => {
    const fixture = TestBed.createComponent(ConnectorsPage);
    fixture.detectChanges();
    http.expectOne('/api/connectors').flush([connector]);
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Demo Billing');
    expect(page.textContent).toContain('Healthy');
    expect(page.textContent).toContain('Secret saved');
    expect(page.querySelector('input[name="credentials"]')).toBeNull();

    const editButton = Array.from(page.querySelectorAll('button')).find(button => button.textContent?.trim() === 'Edit');
    editButton?.click();
    fixture.detectChanges();
    const credentialInput = page.querySelector<HTMLInputElement>('input[name="credentials"]');
    expect(credentialInput).not.toBeNull();
    expect(credentialInput?.value).toBe('');
  });
});

const connector: ConnectorResponse = {
  id: 'ac4f2daa-f843-4d54-a14a-2c3fc8648f76',
  kind: 'billing',
  name: 'Demo Billing',
  baseUrl: 'http://mock-systems:8080',
  authType: 'api_key',
  isEnabled: true,
  lastHealthStatus: 'healthy',
  lastHealthAt: '2026-12-22T09:00:00Z',
  createdAt: '2026-12-22T08:00:00Z',
};
