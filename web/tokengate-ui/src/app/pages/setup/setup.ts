import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { SetupResult } from '../../core/api.models';
import { describeError } from '../../core/format';
import { SessionService } from '../../core/session.service';

@Component({
  selector: 'app-setup',
  imports: [FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="auth-page">
      <div class="auth-card card">
        <div class="auth-brand">
          <span class="brand-mark" aria-hidden="true">TG</span>
          <span class="brand-text">
            <strong>TokenGate</strong>
            <small>First-run setup</small>
          </span>
        </div>

        @if (result(); as setup) {
          <div class="stack">
            <div>
              <h1>Setup complete</h1>
              <p class="muted">
                Store this admin key now. It is shown once and cannot be recovered.
              </p>
            </div>

            @if (notice()) {
              <div class="banner banner-info" role="status">{{ notice() }}</div>
            }

            @if (error()) {
              <div class="error-state" role="alert"><p>{{ error() }}</p></div>
            }

            <div class="inset-panel card-pad">
              <code class="mono key-reveal">{{ setup.key }}</code>
            </div>
            <div class="row">
              <button type="button" class="btn btn-sm" (click)="copy(setup.key, 'Admin key copied.')">
                Copy key
              </button>
              <span class="spacer"></span>
              <button type="button" class="btn btn-primary btn-sm" (click)="openDashboard()" [disabled]="busy()">
                {{ busy() ? 'Opening…' : 'Open dashboard' }}
              </button>
            </div>

            <div class="stack">
              <h2>Send a first request</h2>
              <p class="small muted">
                Point any OpenAI SDK at this gateway. The key belongs to tenant
                <span class="mono">{{ setup.tenantId }}</span>.
              </p>
              <pre class="snippet">{{ setup.sample.curl }}</pre>
              <pre class="snippet">{{ setup.sample.python }}</pre>
            </div>
          </div>
        } @else {
          <div class="stack">
            <div>
              <h1>Create the first admin</h1>
              <p class="muted">
                TokenGate has no admin key yet. Create the first tenant and issue an admin key
                to unlock the console.
              </p>
            </div>

            @if (error()) {
              <div class="error-state" role="alert"><p>{{ error() }}</p></div>
            }

            <form class="stack" (ngSubmit)="complete()">
              <div class="field">
                <label for="setup-tenant">Tenant name</label>
                <input
                  id="setup-tenant"
                  class="input"
                  name="tenant"
                  placeholder="Acme"
                  [ngModel]="tenantName()"
                  (ngModelChange)="tenantName.set($event)"
                />
              </div>
              <div class="field">
                <label for="setup-team">First team (optional)</label>
                <input
                  id="setup-team"
                  class="input"
                  name="team"
                  placeholder="Platform"
                  [ngModel]="teamName()"
                  (ngModelChange)="teamName.set($event)"
                />
              </div>
              <button type="submit" class="btn btn-primary btn-block" [disabled]="busy()">
                {{ busy() ? 'Creating…' : 'Create admin key' }}
              </button>
            </form>
          </div>
        }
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
        width: min(100%, 34rem);
        padding: var(--space-6);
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
      .btn-block {
        width: 100%;
        justify-content: center;
      }
      .key-reveal {
        display: block;
        word-break: break-all;
        user-select: all;
      }
      .snippet {
        margin: 0;
        padding: var(--space-3);
        border-radius: var(--radius-md);
        background: var(--bg-inset);
        font-family: var(--font-mono);
        font-size: 0.75rem;
        white-space: pre-wrap;
        word-break: break-word;
      }
    `,
  ],
})
export class SetupPage {
  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);

  readonly tenantName = signal('');
  readonly teamName = signal('');
  readonly result = signal<SetupResult | null>(null);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);

  constructor() {
    this.api.setupStatus().subscribe({
      next: (status) => {
        if (!status.required) {
          void this.router.navigate(['/login']);
        }
      },
      error: () => void this.router.navigate(['/login']),
    });
  }

  complete(): void {
    const tenantName = this.tenantName().trim();
    if (!tenantName) {
      this.error.set('Tenant name is required.');
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    this.api
      .completeSetup({ tenantName, teamName: this.teamName().trim() || null })
      .subscribe({
        next: (result) => {
          this.result.set(result);
          this.busy.set(false);
        },
        error: (error) => {
          this.error.set(describeError(error));
          this.busy.set(false);
        },
      });
  }

  copy(value: string, message: string): void {
    void navigator.clipboard?.writeText(value);
    this.notice.set(message);
  }

  openDashboard(): void {
    const result = this.result();
    if (!result) {
      return;
    }

    this.busy.set(true);
    this.session.setKey(result.key);
    this.api.whoami().subscribe({
      next: (profile) => {
        this.session.setProfile(profile);
        this.busy.set(false);
        void this.router.navigate(['/overview']);
      },
      error: (error) => {
        this.busy.set(false);
        this.error.set(describeError(error));
      },
    });
  }
}
