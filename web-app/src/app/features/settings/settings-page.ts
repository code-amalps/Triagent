import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { tenantsCurrentGet } from '../../core/api/generated/fn/triagent-api/tenants-current-get';
import { tenantsCurrentPut } from '../../core/api/generated/fn/triagent-api/tenants-current-put';
import { TenantResponse } from '../../core/api/generated/models/tenant-response';
import { TenantSettings } from '../../core/api/generated/models/tenant-settings';
import { AuthStore } from '../../core/auth/auth.store';

type ErrorMap = Readonly<Record<string, string>>;

@Component({
  selector: 'app-settings-page',
  imports: [FormsModule],
  template: `
    <header class="view-heading">
      <div>
        <p class="eyebrow">ADMINISTRATION</p>
        <h1>Settings</h1>
        <p class="subheading">Configure tenant thresholds, reply auto-send, approval safety, and action caps. Safe defaults keep automation off until you opt in.</p>
      </div>
    </header>

    @if (!isAdmin()) {
      <div class="state-box" role="alert" data-testid="settings-denied">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Admin access required</strong>
        <span>Tenant settings are only available to Admins.</span>
      </div>
    } @else if (loading()) {
      <div class="panel settings-skeleton" role="status" aria-busy="true" aria-label="Loading tenant settings">
        <div class="skeleton-line short"></div>
        <div class="skeleton-line"></div>
        <div class="skeleton-line"></div>
        <div class="skeleton-line wide"></div>
      </div>
    } @else if (loadError()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Tenant settings could not be loaded</strong>
        <span>Check your access and connection, then try again.</span>
        <button class="btn small" type="button" (click)="load()">Try again</button>
      </div>
    } @else {
      <form class="settings-form" (ngSubmit)="save()" novalidate>
        <section class="panel settings-section" aria-labelledby="settings-workspace-title">
          <div class="panel-header">
            <h2 id="settings-workspace-title">Workspace</h2>
            <p>Basic tenant identity shown in the console.</p>
          </div>
          <div class="panel-body form-grid">
            <label class="field">
              Tenant name
              <input name="tenantName" [(ngModel)]="tenantName" maxlength="160" autocomplete="organization"
                [attr.aria-invalid]="errors()['tenantName'] ? 'true' : null" aria-describedby="tenant-name-hint">
              <span class="field-hint" id="tenant-name-hint">Up to 160 characters. Saving also records a <span class="mono">tenant.updated</span> audit event.</span>
              @if (errors()['tenantName']) { <span class="field-error" role="alert">{{ errors()['tenantName'] }}</span> }
            </label>
          </div>
        </section>

        <section class="panel settings-section" aria-labelledby="settings-thresholds-title">
          <div class="panel-header">
            <h2 id="settings-thresholds-title">Thresholds</h2>
            <p>Confidence gates for classifying tickets and auto-sending replies.</p>
          </div>
          <div class="panel-body form-grid">
            <label class="field">
              Classification confidence minimum
              <input type="number" name="classifyConfidenceMin" [(ngModel)]="classifyConfidenceMin" min="0" max="1" step="0.01"
                [attr.aria-invalid]="errors()['classifyConfidenceMin'] ? 'true' : null" aria-describedby="classify-confidence-hint">
              <span class="field-hint" id="classify-confidence-hint">Safe default 0.60 (range 0-1). Tickets classified below this threshold escalate for human review instead of acting automatically.</span>
              @if (errors()['classifyConfidenceMin']) { <span class="field-error" role="alert">{{ errors()['classifyConfidenceMin'] }}</span> }
            </label>
            <label class="field">
              Auto-send confidence minimum
              <input type="number" name="autoSendConfidenceMin" [(ngModel)]="autoSendConfidenceMin" min="0" max="1" step="0.01"
                [attr.aria-invalid]="errors()['autoSendConfidenceMin'] ? 'true' : null" aria-describedby="auto-send-confidence-hint">
              <span class="field-hint" id="auto-send-confidence-hint">Safe default 0.85 (range 0-1). A reply is only auto-sent when classification confidence is at or above this value.</span>
              @if (errors()['autoSendConfidenceMin']) { <span class="field-error" role="alert">{{ errors()['autoSendConfidenceMin'] }}</span> }
            </label>
          </div>
        </section>

        <section class="panel settings-section" aria-labelledby="settings-replies-title">
          <div class="panel-header">
            <h2 id="settings-replies-title">Reply auto-send and intake</h2>
            <p>Customer-facing replies require approval unless auto-send is explicitly enabled and every safety condition holds.</p>
          </div>
          <div class="panel-body form-grid">
            <label class="toggle-field wide">
              <input type="checkbox" name="autoSendReplies" [(ngModel)]="autoSendReplies" aria-describedby="auto-send-replies-hint">
              <span>
                <strong>Auto-send replies</strong>
                <small id="auto-send-replies-hint">Safe default off. When on, replies are auto-sent only when the ticket category is listed below, confidence meets the threshold, no planned action is blocked or approval-required, and no prompt injection is flagged. Otherwise POL-051 requires human approval.</small>
              </span>
            </label>
            <label class="field wide">
              Auto-send categories
              <input type="text" name="autoSendCategories" [(ngModel)]="autoSendCategories" maxlength="4000" autocomplete="off"
                placeholder="order_status, billing_refund" [attr.aria-invalid]="errors()['autoSendCategories'] ? 'true' : null" aria-describedby="auto-send-categories-hint">
              <span class="field-hint" id="auto-send-categories-hint">Safe default empty: leave blank to require approval for every reply even when auto-send is on. Enter comma-separated category names such as <span class="mono">order_status</span>; up to 50 categories, 80 characters each.</span>
              @if (errors()['autoSendCategories']) { <span class="field-error" role="alert">{{ errors()['autoSendCategories'] }}</span> }
            </label>
            <label class="toggle-field wide">
              <input type="checkbox" name="autoRunOnIntake" [(ngModel)]="autoRunOnIntake" aria-describedby="auto-run-hint">
              <span>
                <strong>Auto-run tickets on webhook intake</strong>
                <small id="auto-run-hint">Safe default off in stored tenant settings. When enabled, signed webhook intake can start an agent run automatically; manual tickets never auto-start and must be run explicitly.</small>
              </span>
            </label>
          </div>
        </section>

        <section class="panel settings-section" aria-labelledby="settings-approvals-title">
          <div class="panel-header">
            <h2 id="settings-approvals-title">Approval safety and expiry</h2>
            <p>Controls for pending approvals and separation of duties.</p>
          </div>
          <div class="panel-body form-grid">
            <label class="toggle-field wide">
              <input type="checkbox" name="fourEyesRequired" [(ngModel)]="fourEyesRequired" aria-describedby="four-eyes-hint">
              <span>
                <strong>Require four-eyes approval</strong>
                <small id="four-eyes-hint">Safe default on. The user who initiated an execution cannot approve their own request, even with the Approver role. Turning this off weakens separation of duties and allows self-approval.</small>
              </span>
            </label>
            <label class="field">
              Approval TTL (hours)
              <input type="number" name="approvalTtlHours" [(ngModel)]="approvalTtlHours" min="1" max="168" step="1"
                [attr.aria-invalid]="errors()['approvalTtlHours'] ? 'true' : null" aria-describedby="approval-ttl-hint">
              <span class="field-hint" id="approval-ttl-hint">Safe default 24 hours (range 1-168, whole hours). Pending approvals expire after this window, and the execution escalates without running the gated action.</span>
              @if (errors()['approvalTtlHours']) { <span class="field-error" role="alert">{{ errors()['approvalTtlHours'] }}</span> }
            </label>
          </div>
        </section>

        <section class="panel settings-section" aria-labelledby="settings-caps-title">
          <div class="panel-header">
            <h2 id="settings-caps-title">Action caps and velocity limits</h2>
            <p>Hard limits that block refunds, credits, and rapid repeat refunds before any write is attempted.</p>
          </div>
          <div class="panel-body form-grid">
            <label class="field">
              Maximum refund amount
              <input type="number" name="refundMaxAmount" [(ngModel)]="refundMaxAmount" min="0.01" max="10000" step="0.01"
                [attr.aria-invalid]="errors()['refundMaxAmount'] ? 'true' : null" aria-describedby="refund-cap-hint">
              <span class="field-hint" id="refund-cap-hint">Safe default 200 (range 0.01-10000). Refunds above this cap are blocked by policy rather than routed for approval.</span>
              @if (errors()['refundMaxAmount']) { <span class="field-error" role="alert">{{ errors()['refundMaxAmount'] }}</span> }
            </label>
            <label class="field">
              Maximum credit amount
              <input type="number" name="creditMaxAmount" [(ngModel)]="creditMaxAmount" min="0.01" max="10000" step="0.01"
                [attr.aria-invalid]="errors()['creditMaxAmount'] ? 'true' : null" aria-describedby="credit-cap-hint">
              <span class="field-hint" id="credit-cap-hint">Safe default 50 (range 0.01-10000). Account credits above this cap are blocked by policy.</span>
              @if (errors()['creditMaxAmount']) { <span class="field-error" role="alert">{{ errors()['creditMaxAmount'] }}</span> }
            </label>
            <label class="field">
              Maximum refunds per customer in 24 hours
              <input type="number" name="refundVelocityMax24H" [(ngModel)]="refundVelocityMax24H" min="1" max="100" step="1"
                [attr.aria-invalid]="errors()['refundVelocityMax24H'] ? 'true' : null" aria-describedby="refund-velocity-hint">
              <span class="field-hint" id="refund-velocity-hint">Safe default 3 (range 1-100, whole number). A further refund for the same customer in the 24-hour window is blocked once this limit is reached.</span>
              @if (errors()['refundVelocityMax24H']) { <span class="field-error" role="alert">{{ errors()['refundVelocityMax24H'] }}</span> }
            </label>
          </div>
        </section>

        <div class="form-footer">
          <div class="footer-actions">
            <button class="btn primary" type="submit" data-testid="save-settings" [disabled]="saving()">{{ saving() ? 'Saving.' : 'Save settings' }}</button>
            <button class="btn" type="button" data-testid="discard-settings" (click)="discardChanges()" [disabled]="saving() || !loadedTenant()">Discard changes</button>
          </div>
          <p class="field-hint">Changes apply to new executions and approvals evaluated after saving. Saving replaces the tenant settings record and writes an audit event.</p>
          @if (saveError()) { <p class="form-error" role="alert" data-testid="save-error">{{ saveError() }}</p> }
          @if (saveSuccess()) { <p class="form-success" role="status" data-testid="save-success">{{ saveSuccess() }}</p> }
          <p class="sr-only" aria-live="polite" data-testid="settings-live">{{ saveAnnouncement() }}</p>
        </div>
      </form>
    }
  `
})
export class SettingsPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  readonly auth = inject(AuthStore);
  readonly isAdmin = computed(() => this.auth.hasRole('Admin'));
  readonly loading = signal(true);
  readonly loadError = signal(false);
  readonly saving = signal(false);
  readonly errors = signal<ErrorMap>({});
  readonly saveError = signal('');
  readonly saveSuccess = signal('');
  readonly saveAnnouncement = signal('');
  readonly loadedTenant = signal<TenantResponse | null>(null);

  tenantName = '';
  autoRunOnIntake = false;
  autoSendReplies = false;
  autoSendCategories = '';
  classifyConfidenceMin: number | string | null = 0.6;
  autoSendConfidenceMin: number | string | null = 0.85;
  fourEyesRequired = true;
  approvalTtlHours: number | string | null = 24;
  refundMaxAmount: number | string | null = 200;
  creditMaxAmount: number | string | null = 50;
  refundVelocityMax24H: number | string | null = 3;

  ngOnInit(): void {
    if (this.isAdmin()) void this.load();
    else this.loading.set(false);
  }

  async load(): Promise<void> {
    if (!this.isAdmin()) return;
    this.loading.set(true);
    this.loadError.set(false);
    this.saveError.set('');
    this.saveSuccess.set('');
    try {
      const response = await firstValueFrom(tenantsCurrentGet(this.http, this.api.rootUrl));
      const tenant = response.body;
      if (!tenant) throw new Error('Tenant settings response was empty.');
      this.loadedTenant.set(tenant);
      this.applyTenant(tenant);
    } catch {
      this.loadedTenant.set(null);
      this.loadError.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  discardChanges(): void {
    const tenant = this.loadedTenant();
    if (!tenant) return;
    this.applyTenant(tenant);
    this.saveError.set('');
    this.saveSuccess.set('');
    this.saveAnnouncement.set('Unsaved changes discarded.');
  }

  async save(): Promise<void> {
    if (!this.isAdmin() || this.saving()) return;
    this.saveError.set('');
    this.saveSuccess.set('');
    const errors = this.validate();
    this.errors.set(errors);
    if (Object.keys(errors).length > 0) {
      this.saveAnnouncement.set('Settings were not saved. Fix the highlighted fields.');
      return;
    }

    const payload = {
      name: this.tenantName.trim(),
      settings: {
        autoRunOnIntake: this.autoRunOnIntake,
        autoSendReplies: this.autoSendReplies,
        autoSendCategories: this.parseCategories(),
        classifyConfidenceMin: Number(this.classifyConfidenceMin),
        autoSendConfidenceMin: Number(this.autoSendConfidenceMin),
        fourEyesRequired: this.fourEyesRequired,
        approvalTtlHours: Number(this.approvalTtlHours),
        refundMaxAmount: Number(this.refundMaxAmount),
        creditMaxAmount: Number(this.creditMaxAmount),
        refundVelocityMax24H: Number(this.refundVelocityMax24H)
      }
    };

    this.saving.set(true);
    try {
      const response = await firstValueFrom(tenantsCurrentPut(this.http, this.api.rootUrl, { body: payload }));
      const tenant = response.body;
      if (tenant) {
        this.loadedTenant.set(tenant);
        this.applyTenant(tenant);
      }
      this.saveSuccess.set('Settings saved.');
      this.saveAnnouncement.set('Tenant settings saved.');
    } catch (error) {
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      this.saveError.set(status === 403
        ? 'Only an Admin can change tenant settings.'
        : status === 400
          ? 'Some values were rejected by the server. Check the ranges and try again.'
          : 'Settings could not be saved. Check your connection and try again.');
      this.saveAnnouncement.set('Tenant settings could not be saved.');
    } finally {
      this.saving.set(false);
    }
  }

  private applyTenant(tenant: TenantResponse): void {
    const settings: TenantSettings = tenant.settings ?? {};
    this.tenantName = tenant.name ?? '';
    this.autoRunOnIntake = settings.autoRunOnIntake ?? false;
    this.autoSendReplies = settings.autoSendReplies ?? false;
    this.autoSendCategories = (settings.autoSendCategories ?? []).join(', ');
    this.classifyConfidenceMin = toNumber(settings.classifyConfidenceMin, 0.6);
    this.autoSendConfidenceMin = toNumber(settings.autoSendConfidenceMin, 0.85);
    this.fourEyesRequired = settings.fourEyesRequired ?? true;
    this.approvalTtlHours = toNumber(settings.approvalTtlHours, 24);
    this.refundMaxAmount = toNumber(settings.refundMaxAmount, 200);
    this.creditMaxAmount = toNumber(settings.creditMaxAmount, 50);
    this.refundVelocityMax24H = toNumber(settings.refundVelocityMax24H, 3);
    this.errors.set({});
  }

  private parseCategories(): string[] {
    const seen = new Set<string>();
    const categories: string[] = [];
    for (const part of this.autoSendCategories.split(/[\n,]/)) {
      const category = part.trim();
      if (!category || seen.has(category)) continue;
      seen.add(category);
      categories.push(category);
    }
    return categories;
  }

  private validate(): ErrorMap {
    const errors: Record<string, string> = {};
    const name = this.tenantName.trim();
    if (!name) errors['tenantName'] = 'Enter a tenant name.';
    else if (name.length > 160) errors['tenantName'] = 'Tenant name must be 160 characters or fewer.';

    const categories = this.parseCategories();
    if (categories.length > 50) errors['autoSendCategories'] = 'List 50 categories or fewer.';
    else if (categories.some(category => category.length > 80)) errors['autoSendCategories'] = 'Each category must be 80 characters or fewer.';

    this.validateNumber(errors, 'classifyConfidenceMin', this.classifyConfidenceMin, 0, 1,
      'Enter a classification threshold between 0 and 1.');
    this.validateNumber(errors, 'autoSendConfidenceMin', this.autoSendConfidenceMin, 0, 1,
      'Enter an auto-send threshold between 0 and 1.');
    this.validateNumber(errors, 'approvalTtlHours', this.approvalTtlHours, 1, 168,
      'Enter an approval TTL between 1 and 168 whole hours.', true);
    this.validateNumber(errors, 'refundMaxAmount', this.refundMaxAmount, 0.01, 10000,
      'Enter a refund cap between 0.01 and 10000.');
    this.validateNumber(errors, 'creditMaxAmount', this.creditMaxAmount, 0.01, 10000,
      'Enter a credit cap between 0.01 and 10000.');
    this.validateNumber(errors, 'refundVelocityMax24H', this.refundVelocityMax24H, 1, 100,
      'Enter a velocity limit between 1 and 100 whole refunds.', true);
    return errors;
  }

  private validateNumber(errors: Record<string, string>, key: string, value: number | string | null,
    min: number, max: number, message: string, integer = false): void {
    const parsed = toNumber(value, Number.NaN);
    if (!Number.isFinite(parsed) || parsed < min || parsed > max || (integer && !Number.isInteger(parsed))) {
      errors[key] = message;
    }
  }
}

function toNumber(value: number | string | null | undefined, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}
