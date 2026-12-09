import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { ErrorStore } from '../errors/error.store';

export const problemDetailsInterceptor: HttpInterceptorFn = (request, next) => {
  const errors = inject(ErrorStore);
  return next(request).pipe(catchError((error: unknown) => {
    if (error instanceof HttpErrorResponse && !request.url.endsWith('/auth/login')) {
      const title = typeof error.error?.title === 'string' ? error.error.title : 'The request could not be completed.';
      errors.show(title);
    }
    return throwError(() => error);
  }));
};
