import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { SessionService } from './session.service';

/** Attaches the admin key to every API request. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const key = inject(SessionService).adminKey();
  return next(
    key
      ? request.clone({ setHeaders: { Authorization: `Bearer ${key}` } })
      : request,
  );
};
