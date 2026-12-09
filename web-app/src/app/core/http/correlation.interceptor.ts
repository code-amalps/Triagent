import { HttpInterceptorFn } from '@angular/common/http';

export const correlationInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/')) return next(request);
  const correlationId = request.headers.get('X-Correlation-Id') ?? crypto.randomUUID();
  return next(request.clone({ setHeaders: { 'X-Correlation-Id': correlationId } }));
};
