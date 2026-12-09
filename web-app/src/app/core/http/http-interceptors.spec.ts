import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { AuthStore } from '../auth/auth.store';
import { provideApiConfiguration } from '../api/generated/api-configuration';
import { authInterceptor } from '../auth/auth.interceptor';
import { correlationInterceptor } from './correlation.interceptor';
import { problemDetailsInterceptor } from './problem-details.interceptor';
import { ErrorStore } from '../errors/error.store';

describe('HTTP interceptors', () => {
  let client: HttpClient;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [
      provideApiConfiguration('/api'),
      provideHttpClient(withInterceptors([correlationInterceptor, authInterceptor, problemDetailsInterceptor])),
      provideHttpClientTesting(),
    ] });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('adds a correlation id and the bearer token to API requests', () => {
    TestBed.inject(AuthStore).token.set('synthetic.jwt.value');
    client.get('/api/tickets').subscribe();
    const request = http.expectOne('/api/tickets');
    expect(request.request.headers.get('X-Correlation-Id')).toMatch(/^[0-9a-f-]{36}$/i);
    expect(request.request.headers.get('Authorization')).toBe('Bearer synthetic.jwt.value');
    request.flush({ items: [] });
  });

  it('shows a safe ProblemDetails title when an API call fails', () => {
    const errors = TestBed.inject(ErrorStore);
    client.get('/api/tickets').subscribe({ error: () => undefined });
    http.expectOne('/api/tickets').flush({ title: 'Validation failed', detail: 'internal stack trace' }, { status: 400, statusText: 'Bad Request' });
    expect(errors.message()).toBe('Validation failed');
    expect(errors.message()).not.toContain('internal stack trace');
  });
});
