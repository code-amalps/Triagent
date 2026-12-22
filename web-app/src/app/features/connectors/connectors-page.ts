import { Component, OnInit, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { connectorsGet } from '../../core/api/generated/fn/triagent-api/connectors-get';
import { connectorsPost } from '../../core/api/generated/fn/triagent-api/connectors-post';
import { connectorsIdPut } from '../../core/api/generated/fn/triagent-api/connectors-id-put';
import { connectorsIdDelete } from '../../core/api/generated/fn/triagent-api/connectors-id-delete';
import { connectorsIdTestPost } from '../../core/api/generated/fn/triagent-api/connectors-id-test-post';
import { ConnectorResponse } from '../../core/api/generated/models/connector-response';
import { AuthStore } from '../../core/auth/auth.store';

type ConnectorKind = 'helpdesk' | 'crm' | 'billing' | 'email';
type AuthType = 'none' | 'api_key' | 'oauth_client_credentials';

@Component({
  selector: 'app-connectors-page',
  imports: [FormsModule],
  template: `
    <header class="page-heading">
      <div><p class="eyebrow">INTEGRATIONS</p><h1>Connectors</h1><p class="subheading">Manage support systems for this tenant. Credential values are write-only.</p></div>
      @if (auth.hasRole('Admin')) { <button class="primary-button" type="button" (click)="startCreate()">Add connector</button> }
    </header>

    @if (formOpen() && auth.hasRole('Admin')) {
      <section class="editor" aria-labelledby="connector-form-title">
        <div class="editor-heading"><div><p class="eyebrow">CONFIGURATION</p><h2 id="connector-form-title">{{ editingId() ? 'Edit connector' : 'Add connector' }}</h2></div><button class="quiet-button" type="button" (click)="cancelEdit()">Close</button></div>
        <form (ngSubmit)="save()">
          <div class="form-grid">
            <label>System
              <select name="kind" [(ngModel)]="kind" [disabled]="!!editingId()">
                <option value="helpdesk">Helpdesk</option><option value="crm">CRM</option><option value="billing">Billing</option><option value="email">Email</option>
              </select>
            </label>
            <label>Display name<input name="name" [(ngModel)]="name" required maxlength="120" autocomplete="off"></label>
            <label class="wide">Base URL<input name="baseUrl" [(ngModel)]="baseUrl" required type="url" placeholder="https://service.example.test" autocomplete="url"></label>
            <label>Authentication
              <select name="authType" [(ngModel)]="authType"><option value="none">None</option><option value="api_key">API key</option><option value="oauth_client_credentials">OAuth client credentials</option></select>
            </label>
            @if (authType !== 'none') {
              <label class="wide">{{ authType === 'api_key' ? 'API key' : 'Credential JSON' }}
                <input name="credentials" [(ngModel)]="credentials" [type]="authType === 'api_key' ? 'password' : 'text'" [required]="!editingId() || authType !== existingAuthType()" autocomplete="new-password" placeholder="Leave blank to keep the saved value">
              </label>
            }
          </div>
          <p class="security-note">Credentials are encrypted before storage and never returned by the API.</p>
          @if (formError()) { <p class="form-error" role="alert">{{ formError() }}</p> }
          <div class="form-actions"><button class="primary-button" type="submit" [disabled]="saving()">{{ saving() ? 'Saving…' : editingId() ? 'Save changes' : 'Create connector' }}</button><button class="quiet-button" type="button" (click)="cancelEdit()">Cancel</button></div>
        </form>
      </section>
    }

    @if (loadError()) { <div class="empty-state" role="alert"><strong>Connectors could not be loaded</strong><p>Check your access and connection, then try again.</p><button class="quiet-button" type="button" (click)="load()">Retry</button></div> }
    @else if (loading()) { <div class="loading-state" aria-live="polite">Loading connectors…</div> }
    @else if (connectors().length === 0) { <div class="empty-state"><span class="empty-mark" aria-hidden="true">◉</span><strong>No connectors yet</strong><p>Add a helpdesk, CRM, billing, or email connection to this tenant.</p></div> }
    @else {
      <section class="connector-grid" aria-label="Configured connectors">
        @for (connector of connectors(); track connector.id) {
          <article class="connector-card">
            <div class="card-top"><div class="system-mark" aria-hidden="true">{{ iconFor(connector.kind) }}</div><span class="health" [class.healthy]="connector.lastHealthStatus === 'healthy'" [class.unhealthy]="connector.lastHealthStatus === 'unhealthy'">{{ healthLabel(connector) }}</span></div>
            <p class="kind-label">{{ connector.kind }}</p><h2>{{ connector.name }}</h2><p class="base-url">{{ connector.baseUrl }}</p>
            <div class="meta"><span>Authentication</span><strong>{{ authLabel(connector.authType) }} · {{ connector.authType === 'none' ? 'No secret' : 'Secret saved' }}</strong></div>
            <div class="meta"><span>Last checked</span><strong>{{ connector.lastHealthAt ? formatDate(connector.lastHealthAt) : 'Never' }}</strong></div>
            <div class="card-actions">
              <button class="quiet-button" type="button" [disabled]="testingId() === connector.id" (click)="testConnection(connector)">{{ testingId() === connector.id ? 'Testing…' : 'Test connection' }}</button>
              @if (auth.hasRole('Admin')) { <button class="quiet-button" type="button" (click)="startEdit(connector)">Edit</button><button class="danger-button" type="button" (click)="remove(connector)">Remove</button> }
            </div>
          </article>
        }
      </section>
    }
  `,
  styles: [`
    :host { display:block; }.page-heading,.editor-heading { display:flex; align-items:flex-end; justify-content:space-between; gap:1rem; }.page-heading { margin:0 0 1.35rem; }.eyebrow { margin:0 0 .45rem; color:var(--accent); font-size:.66rem; font-weight:700; letter-spacing:.12em; }h1 { margin:0; font-size:1.8rem; letter-spacing:-.045em; }.subheading { margin:.5rem 0 0; color:var(--text-secondary); font-size:.86rem; }
    .primary-button,.quiet-button,.danger-button { border:1px solid var(--border); border-radius:.45rem; background:var(--surface); color:var(--text-primary); min-height:2.35rem; padding:.4rem .75rem; font:inherit; font-size:.76rem; font-weight:600; cursor:pointer; }.primary-button { border-color:var(--accent); background:var(--accent); color:#071a1b; }.danger-button { color:var(--danger); }.primary-button:disabled,.quiet-button:disabled { opacity:.55; cursor:wait; }
    .editor { margin:0 0 1.4rem; padding:1.1rem; border:1px solid var(--border); border-radius:.7rem; background:var(--surface-raised); }.editor-heading { align-items:center; margin-bottom:1rem; }.editor-heading h2,.connector-card h2 { margin:0; font-size:1rem; }.form-grid { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:.9rem; }label { display:grid; gap:.35rem; color:var(--text-secondary); font-size:.72rem; font-weight:600; }.wide { grid-column:1/-1; }input,select { width:100%; box-sizing:border-box; min-height:2.5rem; padding:.55rem .65rem; border:1px solid var(--border); border-radius:.4rem; background:var(--surface); color:var(--text-primary); font:inherit; font-size:.8rem; }input:focus,select:focus,button:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }.security-note,.form-error { margin:.7rem 0 0; font-size:.72rem; }.security-note { color:var(--text-muted); }.form-error { color:var(--danger); }.form-actions { display:flex; gap:.55rem; margin-top:1rem; }
    .connector-grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(260px,1fr)); gap:.85rem; }.connector-card { min-width:0; padding:1rem; border:1px solid var(--border); border-radius:.65rem; background:var(--surface-raised); }.card-top { display:flex; align-items:center; justify-content:space-between; }.system-mark { display:grid; place-items:center; width:2rem; height:2rem; border:1px solid var(--border); border-radius:.5rem; color:var(--accent); }.health { padding:.25rem .48rem; border-radius:99px; background:var(--nav-active); color:var(--text-muted); font-size:.66rem; font-weight:700; }.health.healthy { color:var(--good); background:var(--good-soft); }.health.unhealthy { color:var(--danger); background:var(--danger-soft); }.kind-label { margin:.9rem 0 .2rem; color:var(--text-muted); font-size:.66rem; text-transform:uppercase; letter-spacing:.08em; }.base-url { overflow-wrap:anywhere; margin:.4rem 0 .9rem; color:var(--text-muted); font-size:.7rem; }.meta { display:grid; gap:.2rem; padding:.65rem 0; border-top:1px solid var(--border); }.meta span { color:var(--text-muted); font-size:.66rem; }.meta strong { font-size:.72rem; font-weight:600; }.card-actions { display:flex; flex-wrap:wrap; gap:.4rem; margin-top:.6rem; }.card-actions .quiet-button,.card-actions .danger-button { min-height:2rem; font-size:.68rem; }.empty-state,.loading-state { display:grid; justify-items:start; gap:.35rem; min-height:9rem; align-content:center; padding:1.2rem; border:1px dashed var(--border); border-radius:.65rem; color:var(--text-primary); }.empty-state p { margin:0 0 .4rem; color:var(--text-muted); font-size:.76rem; }.empty-mark { color:var(--accent); }
    @media(max-width:560px) { .page-heading { align-items:flex-start; flex-direction:column; }.form-grid { grid-template-columns:1fr; }.wide { grid-column:auto; } }
  `]
})
export class ConnectorsPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  readonly auth = inject(AuthStore);
  readonly connectors = signal<readonly ConnectorResponse[]>([]);
  readonly loading = signal(true);
  readonly loadError = signal(false);
  readonly formOpen = signal(false);
  readonly editingId = signal<string | null>(null);
  readonly existingAuthType = signal<AuthType>('none');
  readonly saving = signal(false);
  readonly testingId = signal<string | null>(null);
  readonly formError = signal('');
  kind: ConnectorKind = 'helpdesk';
  name = '';
  baseUrl = '';
  authType: AuthType = 'none';
  credentials = '';

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(false);
    try {
      const response = await firstValueFrom(connectorsGet(this.http, this.api.rootUrl));
      this.connectors.set(response.body ?? []);
    } catch {
      this.connectors.set([]);
      this.loadError.set(true);
    } finally { this.loading.set(false); }
  }

  startCreate(): void { this.resetForm(); this.formOpen.set(true); }
  startEdit(connector: ConnectorResponse): void {
    this.resetForm(); this.editingId.set(connector.id); this.existingAuthType.set(connector.authType as AuthType);
    this.kind = connector.kind as ConnectorKind; this.name = connector.name; this.baseUrl = connector.baseUrl; this.authType = connector.authType as AuthType;
    this.formOpen.set(true);
  }
  cancelEdit(): void { this.resetForm(); this.formOpen.set(false); }

  async save(): Promise<void> {
    this.formError.set('');
    if (this.authType !== 'none' && !this.credentials.trim() && (!this.editingId() || this.authType !== this.existingAuthType())) {
      this.formError.set('Enter credentials for this authentication type.'); return;
    }
    this.saving.set(true);
    const credentials = this.credentials.trim() || undefined;
    try {
      if (this.editingId()) {
        await firstValueFrom(connectorsIdPut(this.http, this.api.rootUrl, { id: this.editingId()!, body: { name: this.name.trim(), baseUrl: this.baseUrl.trim(), authType: this.authType, credentials } }));
      } else {
        await firstValueFrom(connectorsPost(this.http, this.api.rootUrl, { body: { kind: this.kind, name: this.name.trim(), baseUrl: this.baseUrl.trim(), authType: this.authType, credentials } }));
      }
      this.cancelEdit();
      await this.load();
    } catch {
      this.formError.set('The connector could not be saved. Check the values and your access, then retry.');
    } finally { this.saving.set(false); }
  }

  async testConnection(connector: ConnectorResponse): Promise<void> {
    this.testingId.set(connector.id);
    try {
      const response = await firstValueFrom(connectorsIdTestPost(this.http, this.api.rootUrl, { id: connector.id }));
      this.replace(response.body);
    } catch {
      this.replace({ ...connector, lastHealthStatus: 'unhealthy', lastHealthAt: new Date().toISOString() });
    } finally { this.testingId.set(null); }
  }

  async remove(connector: ConnectorResponse): Promise<void> {
    if (!globalThis.confirm(`Remove ${connector.name}?`)) return;
    try {
      await firstValueFrom(connectorsIdDelete(this.http, this.api.rootUrl, { id: connector.id }));
      this.connectors.update(items => items.filter(item => item.id !== connector.id));
    } catch { this.loadError.set(true); }
  }

  iconFor(kind: string): string { return ({ helpdesk: 'H', crm: 'C', billing: '$', email: '@' } as const)[kind as ConnectorKind] ?? '•'; }
  authLabel(type: string): string { return type === 'api_key' ? 'API key' : type === 'oauth_client_credentials' ? 'OAuth' : 'None'; }
  healthLabel(connector: ConnectorResponse): string { return connector.lastHealthStatus === 'healthy' ? 'Healthy' : connector.lastHealthStatus === 'unhealthy' ? 'Unhealthy' : 'Not tested'; }
  formatDate(value: string): string { const date = new Date(value); return Number.isNaN(date.valueOf()) ? '—' : new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(date); }

  private replace(updated: ConnectorResponse): void { this.connectors.update(items => items.map(item => item.id === updated.id ? updated : item)); }
  private resetForm(): void {
    this.editingId.set(null); this.existingAuthType.set('none'); this.kind = 'helpdesk'; this.name = ''; this.baseUrl = ''; this.authType = 'none'; this.credentials = ''; this.formError.set('');
  }
}
