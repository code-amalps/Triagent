import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { SetupStatus } from '../../core/api.models';
import { describeError } from '../../core/format';
import { DEV_ADMIN_KEY, SessionService } from '../../core/session.service';

@Component({
  selector: 'app-login',
  imports: [FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="auth-page">
      <div class="auth-card card">
        <div class="auth-brand">
          <span class="brand-mark" aria-hidden="true">TG</span>
          <span class="brand-text">
            <strong>TokenGate</strong>
            <small>LLM gateway console</small>
          </span>
        </div>

        <div class="stack">
          <div>
            <h1>Sign in</h1>
            <p class="muted">
              Use an admin key to manage the gateway, or a viewer key for read-only dashboards.
            </p>
          </div>

          @if (error()) {
            <div class="error-state" role="alert">
              <p>{{ error() }}</p>
            </div>
          }

          <form class="stack" (ngSubmit)="submit()">
            <div class="field">
              <label for="login-key">Admin or viewer key</label>
              <input
                id="login-key"
                class="input mono"
                type="password"
                autocomplete="off"
                spellcheck="false"
                [ngModel]="key()"
                (ngModelChange)="key.set($event)"
                name="key"
              />
              <span class="stat-helper">Stored in this browser only. Sent as a bearer token.</span>
            </div>
            <button type="submit" class="btn btn-primary btn-block" [disabled]="busy()">
              {{ busy() ? 'Checking key…' : 'Sign in' }}
            </button>
          </form>

          <div class="row auth-links">
            @if (status()?.devKeyAvailable) {
              <button type="button" class="btn btn-ghost btn-sm" (click)="useDevKey()">
                Use development key
              </button>
            }
            <span class="spacer"></span>
            <a routerLink="/setup" class="small">First-time setup</a>
          </div>
        </div>
      </div>
    </div>
  `,
  styles: [
    `
      .auth-page {
        min-height: 100dvh;
        display: grid;
        place-items: center;
        padding: var(--space-6);
        background:
          radial-gradient(circle at 20% 15%, var(--accent-50), transparent 55%),
          var(--bg-canvas);
      }
      .auth-card {
        width: min(100%, 26rem);
        padding: var(--space-6);
      }
      .btn-block {
        width: 100%;
        justify-content: center;
      }
      .auth-brand {
        display: flex;
        align-items: center;
        gap: var(--space-3);
        margin-bottom: var(--space-6);
      }
      .brand-text {
        display: flex;
        flex-direction: column;
        line-height: 1.2;
      }
      .brand-text small {
        color: var(--text-tertiary);
        font-size: 0.72rem;
      }
      h1 {
        font-size: 1.45rem;
        margin-bottom: var(--space-2);
      }
      .auth-links {
        align-items: center;
      }
    `,
  ],
})
export class LoginPage {
  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);

  readonly key = signal(this.session.adminKey());
  readonly status = signal<SetupStatus | null>(null);
  readonly error = signal<string | null>(null);
  readonly busy = signal(false);

  constructor() {
    this.api.setupStatus().subscribe({
      next: (status) => {
        this.status.set(status);
        if (status.required) {
          void this.router.navigate(['/setup']);
        }
      },
      error: () => this.status.set(null),
    });
  }

  useDevKey(): void {
    this.key.set(DEV_ADMIN_KEY);
  }

  submit(): void {
    const key = this.key().trim();
    if (!key) {
      this.error.set('Enter an admin or viewer key.');
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    this.session.setKey(key);

    this.api.whoami().subscribe({
      next: (profile) => {
        this.session.setProfile(profile);
        this.busy.set(false);
        void this.router.navigate(['/overview']);
      },
      error: (error) => {
        this.session.clear();
        this.error.set(
          error?.status === 401
            ? 'That key was rejected. Check the key and try again.'
            : describeError(error),
        );
        this.busy.set(false);
      },
    });
  }
}
