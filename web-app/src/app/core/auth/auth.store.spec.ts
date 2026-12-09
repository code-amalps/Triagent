import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideApiConfiguration } from '../api/generated/api-configuration';
import { authInterceptor } from './auth.interceptor';
import { AuthStore } from './auth.store';

describe('AuthStore', () => {
  let store: AuthStore;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [
      provideApiConfiguration('/api'),
      provideHttpClient(withInterceptors([authInterceptor])),
      provideHttpClientTesting(),
    ] });
    store = TestBed.inject(AuthStore);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('keeps the access token in memory and loads the signed-in profile', async () => {
    const login = store.login({ tenantSlug: 'acme-retail', email: 'admin@acme-retail.test', password: 'Demo!12345' });
    const loginRequest = http.expectOne('/api/auth/login');
    expect(loginRequest.request.body).toEqual({ tenantSlug: 'acme-retail', email: 'admin@acme-retail.test', password: 'Demo!12345' });
    expect(loginRequest.request.headers.has('Authorization')).toBe(false);
    loginRequest.flush({ accessToken: 'synthetic.jwt.value', expiresAt: '2026-12-09T12:00:00Z' });
    await Promise.resolve();

    const profileRequest = http.expectOne('/api/auth/me');
    expect(profileRequest.request.headers.get('Authorization')).toBe('Bearer synthetic.jwt.value');
    profileRequest.flush({ userId: 'user-1', tenantId: 'tenant-1', email: 'admin@acme-retail.test', displayName: 'Administrator', role: 'Admin' });
    await login;

    expect(store.user()?.role).toBe('Admin');
    expect(localStorage.getItem('triagent-token')).toBeNull();
    store.clear();
    expect(store.token()).toBeNull();
  });
});
