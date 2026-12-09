import { Injectable, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { authLoginPost } from '../api/generated/fn/triagent-api/auth-login-post';
import { authMeGet } from '../api/generated/fn/triagent-api/auth-me-get';
import { ApiConfiguration } from '../api/generated/api-configuration';
import { LoginRequest } from '../api/generated/models/login-request';
import { UserIdentityResponse } from '../api/generated/models/user-identity-response';

@Injectable({ providedIn: 'root' })
export class AuthStore {
  readonly token = signal<string | null>(null);
  readonly user = signal<UserIdentityResponse | null>(null);
  readonly busy = signal(false);

  constructor(private readonly http: HttpClient, private readonly api: ApiConfiguration) {}

  async login(credentials: LoginRequest): Promise<void> {
    this.busy.set(true);
    try {
      const { body } = await firstValueFrom(authLoginPost(this.http, this.api.rootUrl, { body: credentials }));
      this.token.set(body.accessToken);
      const profile = await firstValueFrom(authMeGet(this.http, this.api.rootUrl));
      this.user.set(profile.body);
    } catch (error) {
      this.clear();
      throw error;
    } finally {
      this.busy.set(false);
    }
  }

  clear(): void {
    this.token.set(null);
    this.user.set(null);
  }

  hasRole(minimum: string): boolean {
    const order: Readonly<Record<string, number>> = { Viewer: 0, Operator: 1, Approver: 2, Admin: 3, Administrator: 3 };
    const role = this.user()?.role ?? '';
    return (order[role] ?? -1) >= (order[minimum] ?? Number.MAX_SAFE_INTEGER);
  }
}
