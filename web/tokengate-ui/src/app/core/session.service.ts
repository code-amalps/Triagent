import { Injectable, computed, signal } from '@angular/core';
import { Profile } from './api.models';

const STORAGE_KEY = 'tg.adminKey';

/** The development key documented in appsettings.json. Never use this in production. */
export const DEV_ADMIN_KEY = 'tg_admin_dev_only_change_me';

/**
 * Holds the dashboard key and the profile returned by /admin/v1/auth/whoami. The key lives in
 * this browser's localStorage; the profile is fetched on each app load.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly adminKey = signal(this.read() ?? '');
  readonly profile = signal<Profile | null>(null);

  readonly hasKey = computed(() => this.adminKey().length > 0);
  readonly role = computed(() => this.profile()?.role ?? null);
  readonly canMutate = computed(() => this.profile()?.role === 'admin');
  readonly isDevKey = computed(() => this.adminKey() === DEV_ADMIN_KEY);

  setKey(key: string): void {
    const trimmed = key.trim();
    this.adminKey.set(trimmed);
    this.profile.set(null);
    if (trimmed) {
      localStorage.setItem(STORAGE_KEY, trimmed);
    } else {
      localStorage.removeItem(STORAGE_KEY);
    }
  }

  setProfile(profile: Profile): void {
    this.profile.set(profile);
  }

  clear(): void {
    this.adminKey.set('');
    this.profile.set(null);
    localStorage.removeItem(STORAGE_KEY);
  }

  private read(): string | null {
    try {
      return localStorage.getItem(STORAGE_KEY);
    } catch {
      return null;
    }
  }
}
