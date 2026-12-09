import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthStore } from './auth.store';

export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthStore);
  return auth.token() && auth.user()
    ? true
    : inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};

export const roleGuard: CanActivateFn = (route) => {
  const auth = inject(AuthStore);
  const minimum = route.data['minRole'];
  return typeof minimum === 'string' && auth.hasRole(minimum)
    ? true
    : inject(Router).createUrlTree(['/dashboard']);
};
