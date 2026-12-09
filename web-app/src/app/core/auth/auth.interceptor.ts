import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { ApiConfiguration } from '../api/generated/api-configuration';
import { AuthStore } from './auth.store';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const token = inject(AuthStore).token();
  const apiRoot = inject(ApiConfiguration).rootUrl;
  if (!token || !apiRoot || !request.url.startsWith(`${apiRoot}/`) || request.url.endsWith('/auth/login')) return next(request);
  return next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }));
};
