import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { ticketsIdGet } from '../../core/api/generated/fn/triagent-api/tickets-id-get';
import { ticketsIdRunPost } from '../../core/api/generated/fn/triagent-api/tickets-id-run-post';
import { TicketDetailResponse } from '../../core/api/generated/models/ticket-detail-response';
import { TicketExecutionSummary } from '../../core/api/generated/models/ticket-execution-summary';
import { AuthStore } from '../../core/auth/auth.store';
import { ExecutionRealtimeEvent, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { formatDateTime } from '../../shared/format';
import { StatusChipComponent } from '../../shared/status-chip';
import { isTerminal } from '../executions/execution-detail.store';

@Component({
  selector: 'app-ticket-detail-page',
  imports: [RouterLink, StatusChipComponent],
  template: `
    <a class="back-link link" routerLink="/tickets"><span aria-hidden="true">&larr;</span> Back to tickets</a>
    @if (loading()) {
      <div class="detail-skeleton" role="status" aria-busy="true" aria-label="Loading ticket">
        <div class="skeleton-line wide"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div>
      </div>
    } @else if (error()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Ticket could not be loaded</strong>
        <span>It may have been removed, or it belongs to another workspace.</span>
        <button class="btn small" type="button" (click)="reload()">Try again</button>
      </div>
    } @else if (detail(); as view) {
      <header class="view-heading">
        <div>
          <p class="eyebrow">TICKET {{ view.ticket.externalId ? '· ' + view.ticket.externalId : '' }}</p>
          <h1>{{ view.ticket.subject }}</h1>
          <p class="subheading"><app-status-chip [status]="view.ticket.status" /> <span class="muted">Customer: {{ view.ticket.customerEmail }}</span></p>
        </div>
        @if (canRun()) {
          <div class="heading-actions">
            <button class="btn primary" type="button" data-testid="run-agent" [disabled]="busy() || isActive()" (click)="run()">
              {{ busy() ? 'Starting...' : runLabel() }}
            </button>
          </div>
        }
      </header>
      @if (actionError()) { <p class="action-error" role="alert">{{ actionError() }}</p> }
      @if (!canRun()) { <p class="hint">A Viewer can review this ticket. Running the agent requires the Operator role.</p> }

      <div class="ticket-grid">
        <section class="panel">
          <header class="panel-header"><h2>Customer request</h2><p>Original message as received from the intake channel.</p></header>
          <div class="panel-body">
            <p class="ticket-body">{{ view.ticket.body }}</p>
            <dl class="meta-grid">
              <div><dt>Source</dt><dd>{{ view.ticket.source }}</dd></div>
              <div><dt>Category</dt><dd data-testid="ticket-category">{{ view.ticket.category ?? 'Uncategorized' }}</dd></div>
              <div><dt>Priority</dt><dd>{{ view.ticket.priority ?? 'Normal' }}</dd></div>
              <div><dt>Created</dt><dd>{{ formatDate(view.ticket.createdAt) }}</dd></div>
              <div><dt>Updated</dt><dd>{{ formatDate(view.ticket.updatedAt) }}</dd></div>
              <div><dt>External ID</dt><dd>{{ view.ticket.externalId ?? '-' }}</dd></div>
            </dl>
          </div>
        </section>

        <aside class="panel execution-card" aria-label="Latest execution">
          <header class="panel-header"><h2>Latest execution</h2><p>Run history and live status for this ticket.</p></header>
          <div class="panel-body">
            @if (view.latestExecution; as latest) {
              <div class="latest-summary" data-testid="latest-execution">
                <div class="latest-row"><app-status-chip [status]="latest.status" /> <span class="muted">Outcome:</span> <strong data-testid="latest-outcome">{{ latest.outcome }}</strong></div>
                <p class="muted">Created {{ formatDate(latest.createdAt) }}</p>
                <a class="link timeline-link" [routerLink]="['/executions', latest.id]">View execution timeline <span aria-hidden="true">&rarr;</span></a>
              </div>
            } @else {
              <p class="muted" data-testid="no-execution">No execution has run for this ticket yet.</p>
              @if (canRun()) { <p class="hint">Select "Run agent" to queue the default support agent.</p> }
            }
            <p class="connection-note"><span class="live-dot" [class.on]="realtime.state() === 'connected'"></span>{{ connectionLabel() }}</p>
          </div>
        </aside>
      </div>
      <div class="sr-only" role="status" aria-live="polite">{{ announcement() }}</div>
    }
  `,
  styles: [`
    :host { display:block; }
    .back-link { display:inline-block; margin:0 0 .8rem; font-size:.78rem; }
    .detail-skeleton { display:grid; gap:.8rem; padding:1.25rem; border:1px solid var(--border); border-radius:.65rem; background:var(--surface); }
    .skeleton-line { width:100%; height:1rem; }.skeleton-line.wide { width:55%; height:1.6rem; }.skeleton-line.short { width:35%; }
    .subheading { display:flex; flex-wrap:wrap; align-items:center; gap:.6rem; }
    .heading-actions { display:flex; gap:.5rem; }
    .action-error { margin:0 0 .9rem; padding:.65rem .85rem; border:1px solid color-mix(in srgb,var(--danger) 40%,transparent); border-radius:.45rem; color:var(--danger); background:var(--danger-soft); font-size:.8rem; }
    .hint { margin:.55rem 0 0; color:var(--text-muted); font-size:.76rem; }
    .ticket-grid { display:grid; grid-template-columns:minmax(0,1.65fr) minmax(16rem,1fr); gap:.9rem; align-items:start; }
    .ticket-body { margin:0 0 1.1rem; padding:.9rem 1rem; border-left:2px solid var(--accent); background:var(--surface-raised); border-radius:0 .45rem .45rem 0; color:var(--text-primary); font-size:.86rem; line-height:1.6; white-space:pre-wrap; overflow-wrap:anywhere; }
    .meta-grid { display:grid; grid-template-columns:repeat(3,minmax(0,1fr)); gap:.8rem 1rem; margin:0; }
    .meta-grid dt { margin:0 0 .2rem; color:var(--text-muted); font-size:.66rem; font-weight:700; letter-spacing:.08em; text-transform:uppercase; }
    .meta-grid dd { margin:0; color:var(--text-secondary); font-size:.8rem; overflow-wrap:anywhere; }
    .latest-summary { display:grid; gap:.55rem; margin-bottom:.9rem; }
    .latest-row { display:flex; flex-wrap:wrap; align-items:center; gap:.45rem; font-size:.8rem; }
    .latest-summary p { margin:0; font-size:.76rem; }
    .timeline-link { font-size:.8rem; font-weight:600; }
    .connection-note { display:flex; align-items:center; margin:.9rem 0 0; padding-top:.75rem; border-top:1px solid var(--border); color:var(--text-muted); font-size:.72rem; }
    @media(max-width:880px) { .ticket-grid { grid-template-columns:1fr; } }
    @media(max-width:560px) { .meta-grid { grid-template-columns:repeat(2,minmax(0,1fr)); } }
  `]
})
export class TicketDetailPage implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthStore);
  readonly realtime = inject(ExecutionRealtimeService);

  readonly ticketId = this.route.snapshot.paramMap.get('id') ?? '';
  readonly detail = signal<TicketDetailResponse | null>(null);
  readonly loading = signal(true);
  readonly error = signal(false);
  readonly busy = signal(false);
  readonly actionError = signal<string | null>(null);
  readonly announcement = signal<string | null>(null);
  readonly canRun = computed(() => this.auth.hasRole('Operator'));
  readonly isActive = computed(() => {
    const latest = this.detail()?.latestExecution;
    return !!latest && !isTerminal(latest.status);
  });
  readonly runLabel = computed(() => {
    const latest = this.detail()?.latestExecution;
    if (!latest) return 'Run agent';
    return isTerminal(latest.status) ? 'Retry agent' : 'Run in progress';
  });
  readonly connectionLabel = computed(() => {
    switch (this.realtime.state()) {
      case 'connected': return 'Live updates connected';
      case 'connecting': return 'Connecting to live updates...';
      case 'reconnecting': return 'Reconnecting to live updates...';
      default: return 'Live updates offline';
    }
  });

  private unsubscribe?: () => void;

  ngOnInit(): void {
    this.unsubscribe = this.realtime.subscribe(event => this.handleEvent(event));
    void this.reload();
  }

  ngOnDestroy(): void {
    this.unsubscribe?.();
  }

  async reload(): Promise<void> {
    this.loading.set(true);
    this.error.set(false);
    try {
      const { body } = await firstValueFrom(ticketsIdGet(this.http, this.api.rootUrl, { id: this.ticketId }));
      this.detail.set(body);
    } catch {
      this.detail.set(null);
      this.error.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  async run(): Promise<void> {
    if (this.busy() || this.isActive()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const { body } = await firstValueFrom(ticketsIdRunPost(this.http, this.api.rootUrl, { id: this.ticketId, body: { agentId: null } }));
      const current = this.detail();
      if (current) {
        this.detail.set({
          ...current,
          ticket: { ...current.ticket, status: 'Triaging' },
          latestExecution: { id: body.executionId, status: 'Queued', outcome: 'None', createdAt: new Date().toISOString() },
        });
      }
      this.announcement.set('Execution queued. Opening the timeline.');
      await this.router.navigate(['/executions', body.executionId]);
    } catch {
      this.actionError.set('The execution could not be started. Check that the ticket is still active and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  formatDate(value: string): string {
    return formatDateTime(value);
  }

  private async refreshQuietly(): Promise<void> {
    try {
      const { body } = await firstValueFrom(ticketsIdGet(this.http, this.api.rootUrl, { id: this.ticketId }));
      this.detail.set(body);
    } catch {
      // Keep the current view; a later refresh or navigation can recover.
    }
  }

  private handleEvent(event: ExecutionRealtimeEvent): void {
    const latest = this.detail()?.latestExecution;
    if (!latest || event.executionId !== latest.id) return;
    if (event.type === 'ExecutionUpdated') {
      const updated: TicketExecutionSummary = { ...latest, status: event.status, outcome: event.outcome };
      this.detail.update(current => current ? { ...current, latestExecution: updated } : current);
      this.announcement.set(`Execution status changed to ${event.status} (${event.outcome}).`);
      if (isTerminal(event.status)) void this.refreshQuietly();
    } else {
      this.announcement.set(`Approval requested for ${event.toolName || 'a tool action'}.`);
      void this.refreshQuietly();
    }
  }
}
