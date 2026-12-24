import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AuthStore } from '../../core/auth/auth.store';
import { ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { elapsedBetween, formatCost, formatDateTime, formatDurationMs, formatTokens, shortId } from '../../shared/format';
import { RedactedJsonPipe, redactSensitiveText } from '../../shared/redacted-json.pipe';
import { StatusChipComponent, statusTone } from '../../shared/status-chip';
import { ExecutionDetailStore, isTerminal } from './execution-detail.store';

type TabId = 'timeline' | 'llm' | 'approvals' | 'audit';

@Component({
  selector: 'app-execution-timeline-page',
  imports: [RouterLink, StatusChipComponent, RedactedJsonPipe],
  template: `
    <a class="back-link link" routerLink="/executions"><span aria-hidden="true">&larr;</span> Back to executions</a>
    @if (store.loading() && !store.detail()) {
      <div class="detail-skeleton" role="status" aria-busy="true" aria-label="Loading execution">
        <div class="skeleton-line wide"></div><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div>
      </div>
    } @else if (store.error() || !store.detail()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Execution could not be loaded</strong>
        <span>It may not exist, or it belongs to another workspace.</span>
        <button class="btn small" type="button" (click)="reload()">Try again</button>
      </div>
    } @else if (store.detail(); as execution) {
      <header class="view-heading">
        <div>
          <p class="eyebrow">EXECUTION <span class="mono">{{ short(execution.id) }}</span></p>
          <h1 class="title-row">
            <app-status-chip [status]="execution.status" />
            <span class="outcome-label" data-testid="execution-outcome">{{ execution.outcome }}</span>
          </h1>
          <p class="subheading">
            Ticket <a class="link mono" [routerLink]="['/tickets', execution.ticketId]">{{ short(execution.ticketId) }}</a>
            <span aria-hidden="true">·</span> Agent v{{ execution.agentVersion }}
            <span aria-hidden="true">·</span> Created {{ formatDate(execution.createdAt) }}
          </p>
        </div>
        <div class="heading-meta">
          <span class="live-label"><span class="live-dot" [class.on]="realtime.state() === 'connected'"></span>{{ connectionLabel() }}</span>
          @if (canOperate()) {
            @if (!terminal()) { <button class="btn danger small" type="button" data-testid="cancel-execution" [disabled]="store.busy()" (click)="cancel()">Cancel</button> }
            @if (terminal()) { <button class="btn small" type="button" data-testid="retry-execution" [disabled]="store.busy()" (click)="retry()">Retry</button> }
          }
        </div>
      </header>

      <div class="live-banner" [class.active]="!terminal()" role="status" aria-live="polite">
        <span class="live-dot" [class.on]="!terminal()"></span>
        <span data-testid="live-status">{{ liveText() }}</span>
      </div>
      @if (execution.error) { <p class="error-banner" role="alert">{{ execution.error }}</p> }
      @if (actionError()) { <p class="error-banner" role="alert">{{ actionError() }}</p> }

      <section class="stat-grid" aria-label="Execution summary">
        <div class="stat-card"><span class="stat-label">Duration</span><strong>{{ duration(execution.startedAt, execution.completedAt) }}</strong></div>
        <div class="stat-card"><span class="stat-label">Prompt tokens</span><strong>{{ formatTokens(execution.promptTokens) }}</strong></div>
        <div class="stat-card"><span class="stat-label">Completion tokens</span><strong>{{ formatTokens(execution.completionTokens) }}</strong></div>
        <div class="stat-card"><span class="stat-label">Cost</span><strong>{{ formatCost(execution.costUsd) }}</strong></div>
        <div class="stat-card"><span class="stat-label">Steps</span><strong>{{ completedSteps() }} / {{ execution.steps.length }}</strong></div>
        <div class="stat-card"><span class="stat-label">LLM calls</span><strong>{{ formatTokens(execution.llmCalls.count) }}</strong></div>
      </section>

      <div class="correlation-row">
        <span class="field-label">Correlation ID</span>
        <code class="mono" data-testid="correlation-id">{{ execution.correlationId }}</code>
        <button class="btn small" type="button" data-testid="copy-correlation" (click)="copyCorrelation(execution.correlationId)">{{ copied() ? 'Copied' : 'Copy' }}</button>
        <span class="sr-only" role="status" aria-live="polite">{{ copyAnnouncement() }}</span>
      </div>

      <div class="tabs" role="tablist" aria-label="Execution details">
        @for (tab of tabs(); track tab.id) {
          <button class="tab" type="button" role="tab" [id]="'tab-' + tab.id" [attr.aria-selected]="activeTab() === tab.id"
            [attr.aria-controls]="'panel-' + tab.id" [attr.tabindex]="activeTab() === tab.id ? 0 : -1" (click)="activeTab.set(tab.id)" (keydown)="onTabKeydown($event, tab.id)">
            {{ tab.label }} <span class="tab-count">{{ tab.count }}</span>
          </button>
        }
      </div>

      @if (activeTab() === 'timeline') {
        <section class="panel" id="panel-timeline" role="tabpanel" aria-labelledby="tab-timeline">
          <header class="panel-header"><h2>Step timeline</h2><p>Input and output are shown as a redacted view; emails and phone numbers are masked.</p></header>
          <div class="panel-body">
            @if (execution.steps.length === 0) {
              <div class="state-box compact" role="status"><span class="state-mark" aria-hidden="true">-</span><strong>No steps recorded yet</strong><span>The execution has not started processing steps.</span></div>
            } @else {
              <ol class="timeline">
                @for (step of execution.steps; track step.id) {
                  <li class="timeline-item" data-testid="timeline-step">
                    <span class="timeline-marker" [class]="'timeline-marker ' + tone(step.status)" aria-hidden="true"></span>
                    <div class="timeline-card">
                      <div class="step-head">
                        <div class="step-title"><span class="step-seq">#{{ step.seq }}</span> <strong>{{ step.kind }}</strong> <span class="muted step-name">{{ step.name }}</span></div>
                        <app-status-chip [status]="step.status" />
                      </div>
                      <dl class="step-stats">
                        <div><dt>Duration</dt><dd>{{ durationMs(step.latencyMs) }}</dd></div>
                        <div><dt>Tokens in / out</dt><dd>{{ formatTokens(step.tokensIn) }} / {{ formatTokens(step.tokensOut) }}</dd></div>
                        <div><dt>Started</dt><dd>{{ formatDate(step.startedAt) }}</dd></div>
                        <div><dt>Ended</dt><dd>{{ formatDate(step.endedAt) }}</dd></div>
                      </dl>
                      @if (step.error) { <p class="step-error" role="note">{{ step.error }}</p> }
                      <details class="step-io">
                        <summary>Input and output (redacted)</summary>
                        <div class="io-grid">
                          <div><span class="io-label">Input</span><pre class="code-block" data-testid="step-input">{{ step.input | redactedJson }}</pre></div>
                          <div><span class="io-label">Output</span><pre class="code-block" data-testid="step-output">{{ step.output | redactedJson }}</pre></div>
                        </div>
                      </details>
                    </div>
                  </li>
                }
              </ol>
            }
          </div>
        </section>
      }

      @if (activeTab() === 'llm') {
        <section class="panel" id="panel-llm" role="tabpanel" aria-labelledby="tab-llm">
          <header class="panel-header"><h2>LLM calls</h2><p>Call metadata and aggregates only; prompt and response text is never exposed by the API.</p></header>
          <div class="panel-body">
            <dl class="llm-summary">
              <div><dt>Calls</dt><dd>{{ formatTokens(execution.llmCalls.count) }}</dd></div>
              <div><dt>Prompt tokens</dt><dd>{{ formatTokens(execution.llmCalls.promptTokens) }}</dd></div>
              <div><dt>Completion tokens</dt><dd>{{ formatTokens(execution.llmCalls.completionTokens) }}</dd></div>
              <div><dt>Cost</dt><dd>{{ formatCost(execution.llmCalls.costUsd) }}</dd></div>
              <div><dt>Latency</dt><dd>{{ durationMs(execution.llmCalls.latencyMs) }}</dd></div>
            </dl>
            @if (execution.llmCalls.calls.length === 0) {
              <div class="state-box compact" role="status"><span class="state-mark" aria-hidden="true">-</span><strong>No LLM calls recorded</strong><span>Calls appear here once a step invokes a provider.</span></div>
            } @else {
              <div class="table-scroll">
                <table class="data-table" data-testid="llm-table">
                  <thead><tr><th scope="col">Purpose</th><th scope="col">Provider / model</th><th scope="col">Prompt</th><th scope="col">Status</th><th scope="col">Tokens (in / out)</th><th scope="col">Cost</th><th scope="col">Latency</th><th scope="col">Created</th></tr></thead>
                  <tbody>
                    @for (call of execution.llmCalls.calls; track call.id) {
                      <tr>
                        <td class="primary-cell">{{ call.purpose }}</td>
                        <td>{{ call.provider }} / {{ call.model }}</td>
                        <td class="mono">{{ call.promptVersion }}</td>
                        <td><app-status-chip [status]="call.status" /></td>
                        <td>{{ formatTokens(call.promptTokens) }} / {{ formatTokens(call.completionTokens) }}</td>
                        <td>{{ formatCost(call.costUsd) }}</td>
                        <td>{{ durationMs(call.latencyMs) }}</td>
                        <td>{{ formatDate(call.createdAt) }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          </div>
        </section>
      }

      @if (activeTab() === 'approvals') {
        <section class="panel" id="panel-approvals" role="tabpanel" aria-labelledby="tab-approvals">
          <header class="panel-header"><h2>Approvals</h2><p>Actions that required a human decision before execution.</p></header>
          <div class="panel-body">
            @if (execution.approvals.length === 0) {
              <div class="state-box compact" role="status"><span class="state-mark" aria-hidden="true">-</span><strong>No approvals requested</strong><span>This run did not propose an action that requires human review.</span></div>
            } @else {
              <div class="approval-list">
                @for (approval of execution.approvals; track approval.id) {
                  <article class="approval-card" data-testid="approval-card">
                    <header class="approval-head">
                      <div><strong>{{ approval.toolName }}</strong> <app-status-chip [status]="approval.status" /></div>
                      <span class="risk" [class]="'risk ' + riskTone(approval.riskLevel)">{{ approval.riskLevel }}</span>
                    </header>
                    <p class="approval-reason">{{ approval.reason }}</p>
                    <dl class="approval-meta">
                      <div><dt>Policy rules</dt><dd>{{ approval.policyRuleIds.join(', ') || '-' }}</dd></div>
                      <div><dt>Args hash</dt><dd class="mono">{{ approval.argsHash }}</dd></div>
                      <div><dt>Requested</dt><dd>{{ formatDate(approval.requestedAt) }}</dd></div>
                      <div><dt>Expires</dt><dd>{{ formatDate(approval.expiresAt) }}</dd></div>
                      <div><dt>Decided</dt><dd>{{ formatDate(approval.decidedAt) }}</dd></div>
                      <div><dt>Decision note</dt><dd>{{ approval.decisionNote ?? '-' }}</dd></div>
                    </dl>
                    <details class="step-io">
                      <summary>Proposed arguments (redacted)</summary>
                      <pre class="code-block">{{ approval.proposedArgs | redactedJson }}</pre>
                    </details>
                  </article>
                }
              </div>
            }
          </div>
        </section>
      }

      @if (activeTab() === 'audit') {
        <section class="panel" id="panel-audit" role="tabpanel" aria-labelledby="tab-audit">
          <header class="panel-header"><h2>Audit trail</h2><p>Events recorded for this execution{{ store.auditTotal() > store.audit().length ? ' (showing the first ' + store.audit().length + ' of ' + store.auditTotal() + ')' : '' }}.</p></header>
          <div class="panel-body">
            @if (store.auditLoading() && store.audit().length === 0) {
              <div class="skeleton-stack" role="status" aria-busy="true" aria-label="Loading audit events"><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div></div>
            } @else if (store.auditError()) {
              <div class="state-box compact" role="alert"><span class="state-mark" aria-hidden="true">!</span><strong>Audit events could not be loaded</strong><button class="btn small" type="button" (click)="store.loadAudit()">Try again</button></div>
            } @else if (store.audit().length === 0) {
              <div class="state-box compact" role="status"><span class="state-mark" aria-hidden="true">-</span><strong>No audit events yet</strong><span>Entries appear as the execution progresses.</span></div>
            } @else {
              <div class="table-scroll">
                <table class="data-table" data-testid="audit-table">
                  <thead><tr><th scope="col">Occurred</th><th scope="col">Action</th><th scope="col">Actor</th><th scope="col">Entity</th><th scope="col">Correlation</th><th scope="col">Reason / summary</th></tr></thead>
                  <tbody>
                    @for (entry of store.audit(); track entry.id) {
                      <tr>
                        <td>{{ formatDate(entry.occurredAt) }}</td>
                        <td class="primary-cell">{{ entry.action }}</td>
                        <td>{{ entry.actorType }} <span class="mono">{{ short(entry.actorId) }}</span></td>
                        <td>{{ entry.entityType }} <span class="mono">{{ short(entry.entityId) }}</span></td>
                        <td class="mono">{{ entry.correlationId }}</td>
                        <td>{{ entry.reason || summary(entry.summary) }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          </div>
        </section>
      }
      <div class="sr-only" role="status" aria-live="polite">{{ store.liveAnnouncement() }}</div>
    }
  `,
  styles: []
})
export class ExecutionTimelinePage implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthStore);
  readonly store = inject(ExecutionDetailStore);
  readonly realtime = inject(ExecutionRealtimeService);

  readonly activeTab = signal<TabId>('timeline');
  readonly copied = signal(false);
  readonly copyAnnouncement = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly canOperate = computed(() => this.auth.hasRole('Operator'));
  readonly terminal = computed(() => {
    const detail = this.store.detail();
    return detail ? isTerminal(detail.status) : true;
  });
  readonly liveText = computed(() => {
    const detail = this.store.detail();
    if (!detail) return '';
    return isTerminal(detail.status)
      ? `Final status: ${detail.status} (${detail.outcome})`
      : `Live status: ${detail.status} (${detail.outcome}) — updates arrive automatically.`;
  });
  readonly connectionLabel = computed(() => {
    switch (this.realtime.state()) {
      case 'connected': return 'Live updates connected';
      case 'connecting': return 'Connecting...';
      case 'reconnecting': return 'Reconnecting...';
      default: return 'Live updates offline';
    }
  });
  readonly completedSteps = computed(() => {
    const steps = this.store.detail()?.steps ?? [];
    return steps.filter(step => ['Succeeded', 'Failed', 'Skipped'].includes(step.status)).length;
  });
  readonly tabs = computed<ReadonlyArray<{ id: TabId; label: string; count: number }>>(() => {
    const detail = this.store.detail();
    return [
      { id: 'timeline', label: 'Timeline', count: detail?.steps.length ?? 0 },
      { id: 'llm', label: 'LLM calls', count: detail?.llmCalls.calls.length ?? 0 },
      { id: 'approvals', label: 'Approvals', count: detail?.approvals.length ?? 0 },
      { id: 'audit', label: 'Audit', count: this.store.audit().length },
    ];
  });

  private paramSubscription?: { unsubscribe(): void };

  ngOnInit(): void {
    this.paramSubscription = this.route.paramMap.subscribe(params => {
      const id = params.get('id') ?? '';
      this.activeTab.set('timeline');
      this.copied.set(false);
      this.actionError.set(null);
      void this.store.load(id);
    });
  }

  ngOnDestroy(): void {
    this.paramSubscription?.unsubscribe();
    this.store.clear();
  }

  reload(): void {
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    if (id) void this.store.load(id);
  }

  async copyCorrelation(correlationId: string): Promise<void> {
    try {
      if (!navigator.clipboard) throw new Error('Clipboard unavailable');
      await navigator.clipboard.writeText(correlationId);
      this.copied.set(true);
      this.copyAnnouncement.set('Correlation ID copied to clipboard.');
    } catch {
      this.copied.set(false);
      this.copyAnnouncement.set('Copy failed. Select the correlation ID and copy it manually.');
    }
  }

  async cancel(): Promise<void> {
    this.actionError.set(null);
    try {
      await this.store.cancel();
    } catch {
      this.actionError.set('The execution could not be cancelled. It may already be finished.');
    }
  }

  async retry(): Promise<void> {
    this.actionError.set(null);
    try {
      const newId = await this.store.retry();
      if (newId) await this.router.navigate(['/executions', newId]);
    } catch {
      this.actionError.set('The execution could not be retried. It may already be active or no longer available.');
    }
  }

  onTabKeydown(event: KeyboardEvent, current: TabId): void {
    if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return;
    event.preventDefault();
    const ids = this.tabs().map(tab => tab.id);
    const index = ids.indexOf(current);
    let nextIndex = index;
    if (event.key === 'ArrowRight') nextIndex = (index + 1) % ids.length;
    else if (event.key === 'ArrowLeft') nextIndex = (index - 1 + ids.length) % ids.length;
    else if (event.key === 'Home') nextIndex = 0;
    else if (event.key === 'End') nextIndex = ids.length - 1;
    const next = ids[nextIndex];
    this.activeTab.set(next);
    setTimeout(() => document.getElementById(`tab-${next}`)?.focus());
  }

  formatDate(value: string | null): string { return formatDateTime(value); }
  durationMs(value: number | string | null): string { return formatDurationMs(value); }
  duration(start: string | null, end: string | null): string { return elapsedBetween(start, end); }
  formatTokens(value: number | string | null): string { return formatTokens(value); }
  formatCost(value: number | string | null): string { return formatCost(value); }
  short(value: string | null): string { return shortId(value); }
  tone(status: string): string { return statusTone(status); }
  riskTone(risk: string): string {
    if (risk === 'WriteHigh') return 'danger';
    if (risk === 'WriteMedium') return 'warning';
    if (risk === 'WriteLow') return 'info';
    return 'neutral';
  }
  summary(value: unknown): string {
    if (value === null || value === undefined) return '-';
    let text: string;
    try { text = JSON.stringify(value); } catch { text = String(value); }
    const redacted = redactSensitiveText(text);
    return redacted.length > 140 ? `${redacted.slice(0, 137)}...` : redacted;
  }
}
