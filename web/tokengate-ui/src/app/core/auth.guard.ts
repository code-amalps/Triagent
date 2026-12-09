import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiService } from './api.service';
import { SessionService } from './session.service';

/**
 * Requires a stored key and a valid admin or viewer profile. Viewers get in as well; the pages
 * hide mutations and the API rejects them server-side.
 */
export const authGuard: CanActivateFn = async () => {
  const session = inject(SessionService);
  const api = inject(ApiService);
  const router = inject(Router);

  if (!session.hasKey()) {
    return router.createUrlTree(['/login']);
  }

  if (session.profile()) {
    return true;
  }

  try {
    session.setProfile(await firstValueFrom(api.whoami()));
    return true;
  } catch {
    session.clear();
    return router.createUrlTree(['/login']);
  }
};
