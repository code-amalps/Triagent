import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import {
  ApiKeyRow,
  CreatedKey,
  PriceRow,
  RoutingConfigResponse,
  RoutingVersionRow,
  RuntimeInfo,
} from '../../core/api.models';
import { dateOnly, dateTime, describeError, money, percentPoints } from '../../core/format';
import { SessionService } from '../../core/session.service';
import { Icon } from '../../shared/icon';

@Component({
  selector: 'app-settings',
  imports: [FormsModule, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Settings</h1>
          <p>Gateway keys, deployment pricing, routing JSON and the effective runtime configuration.</p>
        </div>
        <div class="toolbar">
          <span class="badge" [class]="session.canMutate() ? 'badge-success' : 'badge-neutral'">
            {{ session.canMutate() ? 'Admin · editable' : 'Viewer · read-only' }}
          </span>
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
        </div>
      </div>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      @if (notice()) {
        <div class="banner banner-warning" role="status">
          <span>{{ notice() }}</span>
          <button type="button" class="btn btn-ghost btn-sm" (click)="notice.set(null)">Dismiss</button>
        </div>
      }

      @if (runtime(); as info) {
        <section class="card" aria-labelledby="runtime-heading">
          <div class="card-header">
            <h2 id="runtime-heading">Runtime</h2>
            <span class="badge badge-info">read-only</span>
          </div>
          <div class="card-body">
            <div class="grid">
              <div class="stack">
                <span class="stat-label">Cache</span>
                <div class="dl">
                  <dt>Provider</dt>
                  <dd>{{ info.cache.provider }}</dd>
                  <dt>Enabled</dt>
                  <dd>{{ info.cache.enabled ? 'Yes' : 'No' }}</dd>
                  <dt>Max temperature</dt>
                  <dd>{{ info.cache.maxTemperature }}</dd>
                  <dt>TTL</dt>
                  <dd>{{ info.cache.ttlHours }} h</dd>
                  <dt>Semantic</dt>
                  <dd>{{ info.cache.semanticEnabled ? 'On' : 'Off' }}</dd>
                </div>
              </div>
              <div class="stack">
                <span class="stat-label">Budgets</span>
                <div class="dl">
                  <dt>Enabled</dt>
                  <dd>{{ info.budgets.enabled ? 'Yes' : 'No' }}</dd>
                  <dt>Spend store</dt>
                  <dd>{{ info.budgets.store }}</dd>
                  <dt>Default soft</dt>
                  <dd>{{ info.budgets.defaultSoftPercent }}%</dd>
                  <dt>Fail closed</dt>
                  <dd>{{ info.budgets.failClosed ? 'Yes' : 'No' }}</dd>
                </div>
              </div>
              <div class="stack">
                <span class="stat-label">Routing</span>
                <div class="dl">
                  <dt>Deployments</dt>
                  <dd>{{ info.routing.deployments.join(', ') }}</dd>
                  <dt>Aliases</dt>
                  <dd>{{ info.routing.aliases.join(', ') }}</dd>
                  <dt>Policies</dt>
                  <dd>{{ info.routing.policies.join(', ') }}</dd>
                  <dt>Retries</dt>
                  <dd>{{ info.routing.retryCount }}</dd>
                  <dt>Circuit</dt>
                  <dd>{{ info.routing.circuitFailureThreshold }} failures · {{ info.routing.circuitBreakSeconds }}s</dd>
                </div>
              </div>
              <div class="stack">
                <span class="stat-label">Providers</span>
                <div class="dl">
                  <dt>Mock</dt>
                  <dd>Always available</dd>
                  <dt>OpenAI-compatible</dt>
                  <dd>{{ info.providers.openAiCompat ? 'Configured' : 'Not configured' }}</dd>
                  <dt>Azure OpenAI</dt>
                  <dd>{{ info.providers.azureOpenAi ? 'Configured' : 'Not configured' }}</dd>
                </div>
              </div>
              <div class="stack">
                <span class="stat-label">Payload logging</span>
                <div class="dl">
                  <dt>Enabled</dt>
                  <dd>{{ info.payloadLogging.enabled ? 'Yes' : 'No' }}</dd>
                  <dt>Sample rate</dt>
                  <dd>{{ info.payloadLogging.sampleRate }}</dd>
                  <dt>Retention</dt>
                  <dd>{{ info.payloadLogging.retentionDays }} days</dd>
                  <dt>Prompt cap</dt>
                  <dd>{{ info.payloadLogging.maxPromptChars }} chars</dd>
                </div>
              </div>
              <div class="stack">
                <span class="stat-label">Evaluation</span>
                <div class="dl">
                  <dt>Enabled</dt>
                  <dd>{{ info.evaluation.enabled ? 'Yes' : 'No' }}</dd>
                  <dt>Sample rate</dt>
                  <dd>{{ info.evaluation.sampleRate }}</dd>
                  <dt>Judge</dt>
                  <dd class="mono">{{ info.evaluation.judgeDeployment }}</dd>
                  <dt>Rubric</dt>
                  <dd>{{ info.evaluation.rubricVersion }}</dd>
                  <dt>Batch</dt>
                  <dd>{{ info.evaluation.batchSize }} · every {{ info.evaluation.workerIntervalSeconds }}s</dd>
                </div>
              </div>
            </div>
            <p class="small muted" style="margin-top: var(--space-4)">
              Payloads are redacted before persistence, never logged raw, and deleted after the retention
              window. Judge calls are flagged internal and excluded from savings.
            </p>
          </div>
        </section>
      }

      <section class="card" aria-labelledby="keys-heading">
        <div class="card-header">
          <h2 id="keys-heading">Gateway keys</h2>
          <span class="badge badge-neutral">{{ keys().length }}</span>
        </div>
        <div class="card-body">
          @if (session.canMutate()) {
            <div class="field-row">
              <div class="field">
                <label for="k-team">Team id (optional)</label>
                <input id="k-team" class="input" placeholder="Any team" [ngModel]="keyTeam()" (ngModelChange)="keyTeam.set($event)" />
              </div>
              <div class="field">
                <label for="k-app">Default app (optional)</label>
                <input id="k-app" class="input" placeholder="Any app" [ngModel]="keyApp()" (ngModelChange)="keyApp.set($event)" />
              </div>
              <div class="field">
                <label for="k-role">Role</label>
                <select id="k-role" class="select" [ngModel]="keyRole()" (ngModelChange)="keyRole.set($event)">
                  <option value="gateway">Gateway — calls /v1 only</option>
                  <option value="viewer">Viewer — reads the console</option>
                  <option value="admin">Admin — full control</option>
                </select>
              </div>
              <div class="field checkbox-field">
                <label class="checkbox"><input type="checkbox" [ngModel]="keyLogging()" (ngModelChange)="keyLogging.set($event)" /> Allow logging</label>
              </div>
              <div class="field">
                <label>&nbsp;</label>
                <button type="button" class="btn btn-primary" (click)="createKey()" [disabled]="creatingKey()">
                  <app-icon name="plus" />
                  {{ creatingKey() ? 'Creating…' : 'Create key' }}
                </button>
              </div>
            </div>
          } @else {
            <p class="small muted">
              Viewer keys can read key metadata. Create, revoke and role changes require an admin key.
            </p>
          }
        </div>
        @if (keys().length === 0) {
          <div class="empty">No gateway keys yet.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Prefix</th>
                  <th scope="col">Tenant</th>
                  <th scope="col">Team</th>
                  <th scope="col">Default app</th>
                  <th scope="col">Role</th>
                  <th scope="col">Logging</th>
                  <th scope="col">Created</th>
                  <th scope="col">Last used</th>
                  <th scope="col">State</th>
                  <th scope="col"><span class="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                @for (key of keys(); track key.id) {
                  <tr>
                    <td class="mono">{{ key.keyPrefix }}…</td>
                    <td class="mono">{{ key.tenantId }}</td>
                    <td class="mono">{{ key.teamId ?? '—' }}</td>
                    <td>{{ key.defaultApp ?? '—' }}</td>
                    <td>
                      <span class="badge" [class]="roleBadge(key.role)">{{ key.role }}</span>
                    </td>
                    <td>{{ key.allowLogging ? 'Yes' : 'No' }}</td>
                    <td>{{ dateOnly(key.createdAt) }}</td>
                    <td>{{ key.lastUsedAt ? dateTime(key.lastUsedAt) : '—' }}</td>
                    <td>
                      <span class="badge" [class]="key.revokedAt ? 'badge-neutral' : 'badge-success'">
                        {{ key.revokedAt ? 'Revoked' : 'Active' }}
                      </span>
                    </td>
                    <td class="num">
                      @if (!key.revokedAt && session.canMutate() && key.id !== session.profile()?.keyId) {
                        <button type="button" class="btn btn-danger btn-sm" (click)="revokeKey(key)">Revoke</button>
                      } @else if (!key.revokedAt && key.id === session.profile()?.keyId) {
                        <span class="small tertiary">Current</span>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>

      <section class="card" aria-labelledby="pricing-heading">
        <div class="card-header">
          <h2 id="pricing-heading">Deployment pricing</h2>
          <span class="badge badge-neutral">{{ prices().length }}</span>
        </div>
        <div class="card-body">
          @if (session.canMutate()) {
            <div class="field-row">
              <div class="field">
                <label for="p-deploy">Deployment</label>
                <input id="p-deploy" class="input" placeholder="mock-small" [ngModel]="priceDeployment()" (ngModelChange)="priceDeployment.set($event)" />
              </div>
              <div class="field">
                <label for="p-in">Input / 1M USD</label>
                <input id="p-in" class="input" type="number" min="0" step="0.01" [ngModel]="priceIn()" (ngModelChange)="priceIn.set($event)" />
              </div>
              <div class="field">
                <label for="p-out">Output / 1M USD</label>
                <input id="p-out" class="input" type="number" min="0" step="0.01" [ngModel]="priceOut()" (ngModelChange)="priceOut.set($event)" />
              </div>
              <div class="field">
                <label>&nbsp;</label>
                <button type="button" class="btn btn-primary" (click)="createPrice()" [disabled]="creatingPrice()">
                  <app-icon name="plus" />
                  {{ creatingPrice() ? 'Adding…' : 'Add price' }}
                </button>
              </div>
            </div>
          } @else {
            <p class="small muted">Prices are shared by every key. Only admins can add a price row.</p>
          }
        </div>
        @if (prices().length === 0) {
          <div class="empty">No prices. Seed the demo tenant or add a deployment price.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Deployment</th>
                  <th scope="col" class="num">Input / 1M</th>
                  <th scope="col" class="num">Output / 1M</th>
                  <th scope="col" class="num">Cached input / 1M</th>
                  <th scope="col">Effective from</th>
                </tr>
              </thead>
              <tbody>
                @for (price of prices(); track price.id) {
                  <tr>
                    <td class="mono">{{ price.deployment }}</td>
                    <td class="num">{{ money(price.inPer1MUsd) }}</td>
                    <td class="num">{{ money(price.outPer1MUsd) }}</td>
                    <td class="num">{{ price.cachedInPer1MUsd === null ? '—' : money(price.cachedInPer1MUsd) }}</td>
                    <td>{{ dateOnly(price.effectiveFrom) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>

      <div class="split">
        <section class="card split-main" aria-labelledby="routing-editor-heading">
          <div class="card-header">
            <h2 id="routing-editor-heading">Routing JSON</h2>
            <span class="badge badge-info">version {{ routingVersion() }}</span>
          </div>
          <div class="card-body stack">
            <p class="small muted">
              Saving validates aliases, targets, cycles and experiment weights before the live config changes.
            </p>
            <textarea
              class="textarea"
              spellcheck="false"
              aria-label="Routing configuration JSON"
              [readonly]="!session.canMutate()"
              [ngModel]="routingJson()"
              (ngModelChange)="routingJson.set($event)"
            ></textarea>
            <div class="row">
              @if (routingError()) {
                <span class="small" style="color: var(--danger-600)">{{ routingError() }}</span>
              }
              <span class="spacer"></span>
              <button type="button" class="btn btn-sm" (click)="resetRouting()">Reset</button>
              @if (session.canMutate()) {
                <button type="button" class="btn btn-primary btn-sm" (click)="saveRouting()" [disabled]="savingRouting()">
                  {{ savingRouting() ? 'Saving…' : 'Validate & save' }}
                </button>
              }
            </div>
          </div>
        </section>

        <section class="card split-side" aria-labelledby="versions-heading">
          <div class="card-header">
            <h2 id="versions-heading">Version history</h2>
          </div>
          <div class="card-body">
            @if (versions().length === 0) {
              <div class="empty">No persisted versions yet.</div>
            } @else {
              <ul class="version-list">
                @for (version of versions(); track version.version) {
                  <li>
                    <div>
                      <strong>v{{ version.version }}</strong>
                      <span class="small muted"> · {{ dateTime(version.createdAt) }}</span>
                      <div class="small tertiary">{{ version.comment ?? 'No comment' }}</div>
                    </div>
                    <button type="button" class="btn btn-ghost btn-sm" (click)="loadVersion(version.version)">Load</button>
                  </li>
                }
              </ul>
            }
          </div>
        </section>
      </div>

      <section class="card" aria-labelledby="logging-heading">
        <div class="card-header">
          <h2 id="logging-heading">Logging &amp; sampling</h2>
        </div>
        <div class="card-body stack">
          <p class="small muted">
            Per-key payload logging, redaction and global sampling are configured by the P7 logging
            pipeline. The gateway currently records metadata only; no prompt or response bodies are stored.
          </p>
          <div class="dl">
            <dt>Payload logging</dt>
            <dd>Not enabled (P7)</dd>
            <dt>Redaction</dt>
            <dd>Not enabled (P7)</dd>
            <dt>Key logging flag</dt>
            <dd>Recorded per key, enforced when payload logging ships</dd>
          </div>
        </div>
      </section>
    </div>

    @if (newKey(); as created) {
      <div class="modal-backdrop">
        <div class="modal" role="dialog" aria-modal="true" aria-labelledby="new-key-title">
          <div class="card-header">
            <h2 id="new-key-title">Key created</h2>
          </div>
          <div class="card-body stack">
            <p class="small muted">{{ created.warning }}</p>
            <div class="inset-panel card-pad">
              <code class="mono key-reveal">{{ created.key }}</code>
            </div>
            <div class="dl">
              <dt>Prefix</dt>
              <dd class="mono">{{ created.keyPrefix }}</dd>
              <dt>Role</dt>
              <dd>{{ created.role }}</dd>
              <dt>Tenant</dt>
              <dd class="mono">{{ created.tenantId }}</dd>
            </div>
          </div>
          <div class="drawer-footer">
            <button type="button" class="btn btn-sm" (click)="copyKey(created.key)">Copy</button>
            <button type="button" class="btn btn-primary btn-sm" (click)="newKey.set(null)">Done</button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .checkbox-field {
        justify-content: center;
      }
      .version-list {
        list-style: none;
        margin: 0;
        padding: 0;
        display: flex;
        flex-direction: column;
        gap: var(--space-2);
      }
      .version-list li {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: var(--space-2);
        padding: var(--space-2) var(--space-3);
        border-radius: var(--radius-md);
        background: var(--bg-subtle);
      }
      .key-reveal {
        display: block;
        word-break: break-all;
        user-select: all;
      }
      .sr-only {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
        white-space: nowrap;
      }
    `,
  ],
})
export class SettingsPage {
  private readonly api = inject(ApiService);
  readonly session = inject(SessionService);

  readonly runtime = signal<RuntimeInfo | null>(null);
  readonly keys = signal<ApiKeyRow[]>([]);
  readonly prices = signal<PriceRow[]>([]);
  readonly versions = signal<RoutingVersionRow[]>([]);
  readonly routingVersion = signal(0);
  readonly routingJson = signal('');
  readonly routingError = signal<string | null>(null);
  readonly savingRouting = signal(false);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);

  readonly keyTeam = signal('');
  readonly keyApp = signal('');
  readonly keyRole = signal<'admin' | 'viewer' | 'gateway'>('gateway');
  readonly keyLogging = signal(true);
  readonly creatingKey = signal(false);
  readonly newKey = signal<CreatedKey | null>(null);

  readonly priceDeployment = signal('');
  readonly priceIn = signal(0.15);
  readonly priceOut = signal(0.6);
  readonly creatingPrice = signal(false);

  readonly money = money;
  readonly dateOnly = dateOnly;
  readonly dateTime = dateTime;
  readonly percentPoints = percentPoints;

  roleBadge(role: string): string {
    return role === 'admin' ? 'badge-danger' : role === 'viewer' ? 'badge-info' : 'badge-neutral';
  }

  constructor() {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    forkJoin({
      runtime: this.api.runtime(),
      keys: this.api.keys(),
      prices: this.api.prices(),
      routing: this.api.routing(),
      versions: this.api.routingVersions(),
    }).subscribe({
      next: (result) => {
        this.runtime.set(result.runtime);
        this.keys.set(result.keys.data);
        this.prices.set(result.prices.data);
        this.applyRouting(result.routing);
        this.versions.set(result.versions.data);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  createKey(): void {
    this.creatingKey.set(true);
    this.api
      .createKey({
        teamId: this.keyTeam().trim() || null,
        defaultApp: this.keyApp().trim() || null,
        role: this.keyRole(),
        allowLogging: this.keyLogging(),
      })
      .subscribe({
        next: (created) => {
          this.newKey.set(created);
          this.creatingKey.set(false);
          this.load();
        },
        error: (error) => {
          this.notice.set(describeError(error));
          this.creatingKey.set(false);
        },
      });
  }

  revokeKey(key: ApiKeyRow): void {
    if (!window.confirm(`Revoke key ${key.keyPrefix}…? Existing clients will stop working.`)) {
      return;
    }

    this.api.revokeKey(key.id).subscribe({
      next: () => this.load(),
      error: (error) => this.notice.set(describeError(error)),
    });
  }

  copyKey(key: string): void {
    void navigator.clipboard?.writeText(key);
    this.notice.set('Key copied to the clipboard.');
  }

  createPrice(): void {
    const deployment = this.priceDeployment().trim();
    if (!deployment) {
      this.notice.set('Deployment name is required.');
      return;
    }

    this.creatingPrice.set(true);
    this.api
      .createPrice({
        deployment,
        inPer1MUsd: Number(this.priceIn()),
        outPer1MUsd: Number(this.priceOut()),
      })
      .subscribe({
        next: () => {
          this.priceDeployment.set('');
          this.creatingPrice.set(false);
          this.load();
        },
        error: (error) => {
          this.notice.set(describeError(error));
          this.creatingPrice.set(false);
        },
      });
  }

  saveRouting(): void {
    this.routingError.set(null);
    let parsed: unknown;
    try {
      parsed = JSON.parse(this.routingJson());
    } catch (error) {
      this.routingError.set(error instanceof Error ? error.message : 'Invalid JSON.');
      return;
    }

    this.savingRouting.set(true);
    this.api.putRouting(parsed).subscribe({
      next: (response) => {
        this.applyRouting(response as RoutingConfigResponse);
        this.savingRouting.set(false);
        this.notice.set('Routing configuration validated and applied.');
        this.api.routingVersions().subscribe({
          next: (versions) => this.versions.set(versions.data),
        });
      },
      error: (error) => {
        const detail = (error as { error?: { errors?: string[] } })?.error?.errors;
        this.routingError.set(
          Array.isArray(detail) && detail.length > 0 ? detail.join(' ') : describeError(error),
        );
        this.savingRouting.set(false);
      },
    });
  }

  resetRouting(): void {
    this.api.routing().subscribe({
      next: (response) => this.applyRouting(response),
      error: (error) => this.routingError.set(describeError(error)),
    });
  }

  loadVersion(version: number): void {
    this.api.routingVersion(version).subscribe({
      next: (response) => {
        this.applyRouting(response);
        this.notice.set(`Loaded routing version ${version} into the editor. Saving will append a new version.`);
      },
      error: (error) => this.notice.set(describeError(error)),
    });
  }

  private applyRouting(response: RoutingConfigResponse): void {
    this.routingVersion.set(response.version ?? 0);
    this.routingJson.set(JSON.stringify(response.config, null, 2));
  }
}
