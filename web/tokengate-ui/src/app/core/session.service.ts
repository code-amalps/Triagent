import { Injectable, signal } from '@angular/core';

const STORAGE_KEY = 'tg.adminKey';
const DEV_ADMIN_KEY = 'tg_admin_dev_only_change_me';

/**
 * Holds the admin key used for dashboard requests. P6 is a local admin console;
 * real login, roles and audit arrive in P6b.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly adminKey = signal(this.read() ?? DEV_ADMIN_KEY);

  readonly isDevKey = signal(this.read() === null);

  save(key: string): void {
    const trimmed = key.trim();
    this.adminKey.set(trimmed);
    this.isDevKey.set(false);
    localStorage.setItem(STORAGE_KEY, trimmed);
  }

  resetToDev(): void {
    localStorage.removeItem(STORAGE_KEY);
    this.adminKey.set(DEV_ADMIN_KEY);
    this.isDevKey.set(true);
  }

  private read(): string | null {
    try {
      return localStorage.getItem(STORAGE_KEY);
    } catch {
      return null;
    }
  }
}
