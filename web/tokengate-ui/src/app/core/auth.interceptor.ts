import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { SessionService } from './session.service';

/** Attaches the dashboard key to every API request and signs out on a rejected key. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const session = inject(SessionService);
  const router = inject(Router);
  const key = session.adminKey();

  return next(
    key ? request.clone({ setHeaders: { Authorization: `Bearer ${key}` } }) : request,
  ).pipe(
    catchError((error: unknown) => {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 401 &&
        !request.url.includes('/admin/v1/setup') &&
        router.url !== '/login'
      ) {
        session.clear();
        void router.navigate(['/login']);
      }

      return throwError(() => error);
    }),
  );
};
