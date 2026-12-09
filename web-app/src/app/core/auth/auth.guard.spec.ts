import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { AuthStore } from './auth.store';
import { authGuard, roleGuard } from './auth.guard';

describe('auth guards', () => {
  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter([])] }));

  it('redirects anonymous users to login with their requested route', () => {
    const result = TestBed.runInInjectionContext(() => authGuard({} as never, { url: '/tickets' } as never));
    expect(TestBed.inject(Router).serializeUrl(result as ReturnType<Router['createUrlTree']>)).toContain('returnUrl=%2Ftickets');
  });

  it('allows an Admin through an Operator role guard', () => {
    const auth = TestBed.inject(AuthStore);
    auth.user.set({ userId: 'u1', tenantId: 't1', email: 'admin@example.test', displayName: 'Admin User', role: 'Admin' });
    const result = TestBed.runInInjectionContext(() => roleGuard({ data: { minRole: 'Operator' } } as never, {} as never));
    expect(result).toBe(true);
  });
});
