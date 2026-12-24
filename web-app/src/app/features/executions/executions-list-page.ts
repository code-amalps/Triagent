import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ExecutionRealtimeEvent, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { elapsedBetween, formatCost, formatDateTime, formatDurationMs, formatTokens, shortId } from '../../shared/format';
import { StatusChipComponent } from '../../shared/status-chip';
import { ExecutionListStore } from './execution-list.store';

@Component({
  selector: 'app-executions-list-page',
  imports: [RouterLink, StatusChipComponent],
  template: `
    <header class="view-heading">
      <div>
        <p class="eyebrow">OPERATIONS</p>
        <h1>Executions</h1>
        <p class="subheading">Track every agent run, its outcome, token usage, and live status.</p>
      </div>
      <div class="heading-meta">
        <span class="live-label"><span class="live-dot" [class.on]="realtime.state() === 'connected'"></span>{{ connectionLabel() }}</span>
        <span class="record-count">{{ totalLabel() }}</span>
      </div>
    </header>

    <section class="panel filter-bar" aria-label="Execution filters">
      <label class="field">Status
        <select name="status" [value]="store.filters().status" (change)="onFilter('status', $event)">
          <option value="">All statuses</option>
          @for (status of statuses; track status) { <option [value]="status">{{ status }}</option> }
        </select>
      </label>
      <label class="field">Outcome
        <select name="outcome" [value]="store.filters().outcome" (change)="onFilter('outcome', $event)">
          <option value="">All outcomes</option>
          @for (outcome of outcomes; track outcome) { <option [value]="outcome">{{ outcome }}</option> }
        </select>
      </label>
      @if (store.filters().status || store.filters().outcome) {
        <button class="btn small" type="button" (click)="clearFilters()">Clear filters</button>
      }
    </section>

    @if (store.loading()) {
      <div class="table-scroll skeleton-table" role="status" aria-busy="true" aria-label="Loading executions">
        @for (row of [1, 2, 3]; track row) {
          <div class="skeleton-row"><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div></div>
        }
      </div>
    } @else if (store.error()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Executions could not be loaded</strong>
        <span>Check your connection and try again.</span>
        <button class="btn small" type="button" (click)="reload()">Try again</button>
      </div>
    } @else if (store.items().length === 0) {
      <div class="state-box" role="status">
        <span class="state-mark" aria-hidden="true">-</span>
        <strong>No executions match these filters</strong>
        <span>Open a ticket and run the agent, or clear the filters to see all runs.</span>
        <a class="link" routerLink="/tickets">Go to tickets</a>
      </div>
    } @else {
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th scope="col">Status</th><th scope="col">Outcome</th><th scope="col">Ticket</th><th scope="col">Created</th>
              <th scope="col">Duration</th><th scope="col">Tokens</th><th scope="col">Cost</th><th scope="col">Correlation</th>
            </tr>
          </thead>
          <tbody>
            @for (execution of store.items(); track execution.id) {
              <tr data-testid="execution-row">
                <td><a class="status-link" data-testid="execution-link" [routerLink]="['/executions', execution.id]" [attr.aria-label]="'Open execution with status ' + execution.status"><app-status-chip [status]="execution.status" /></a></td>
                <td><app-status-chip [status]="execution.outcome" /></td>
                <td><a class="link mono" [routerLink]="['/tickets', execution.ticketId]">{{ short(execution.ticketId) }}</a></td>
                <td>{{ formatDate(execution.createdAt) }}</td>
                <td>{{ duration(execution.startedAt, execution.completedAt) }}</td>
                <td>{{ tokens(execution) }}</td>
                <td>{{ cost(execution.costUsd) }}</td>
                <td class="mono">{{ short(execution.correlationId) }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <footer class="pager">
        <span class="muted">Page {{ store.page() }} of {{ store.totalPages() }}</span>
        <div class="pager-actions">
          <button class="btn small" type="button" [disabled]="!store.hasPrevious() || store.loading()" (click)="store.previous()">Previous</button>
          <button class="btn small" type="button" [disabled]="!store.hasNext() || store.loading()" (click)="store.next()">Next</button>
        </div>
      </footer>
    }
    <div class="sr-only" role="status" aria-live="polite">{{ announcement() }}</div>
  `,
  styles: [`
    :host { display:block; }
    .heading-meta { display:flex; align-items:center; gap:.8rem; }
    .skeleton-table { padding:.9rem 1rem; display:grid; gap:.9rem; }
    .skeleton-row { display:grid; grid-template-columns:1fr 1.4fr .6fr; gap:1rem; align-items:center; }
    .skeleton-row .skeleton-line.short { width:70%; }
    .status-link { text-decoration:none; display:inline-flex; }
    .pager { display:flex; align-items:center; justify-content:space-between; gap:1rem; margin-top:.75rem; font-size:.76rem; }
    .pager-actions { display:flex; gap:.45rem; }
    @media(max-width:560px) { .heading-meta { align-items:flex-start; flex-direction:column; gap:.4rem; } }
  `]
})
export class ExecutionsListPage implements OnInit, OnDestroy {
  readonly store = inject(ExecutionListStore);
  readonly realtime = inject(ExecutionRealtimeService);
  readonly announcement = signal<string | null>(null);
  readonly statuses = ['Queued', 'Running', 'AwaitingApproval', 'Succeeded', 'Failed', 'Abstained', 'Cancelled'];
  readonly outcomes = ['None', 'Resolved', 'Escalated', 'Abstained'];
  readonly totalLabel = computed(() => {
    const total = this.store.total();
    return `${total} execution${total === 1 ? '' : 's'}`;
  });
  readonly connectionLabel = computed(() => {
    switch (this.realtime.state()) {
      case 'connected': return 'Live updates on';
      case 'connecting': return 'Connecting...';
      case 'reconnecting': return 'Reconnecting...';
      default: return 'Live updates off';
    }
  });

  private unsubscribe?: () => void;

  ngOnInit(): void {
    this.unsubscribe = this.realtime.subscribe(event => this.handleEvent(event));
    void this.store.load(1);
  }

  ngOnDestroy(): void {
    this.unsubscribe?.();
  }

  onFilter(key: 'status' | 'outcome', event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    void this.store.applyFilters({ [key]: value });
  }

  clearFilters(): void {
    void this.store.applyFilters({ status: '', outcome: '' });
  }

  reload(): void {
    void this.store.load(this.store.page());
  }

  formatDate(value: string | null): string { return formatDateTime(value); }
  duration(start: string | null, end: string | null): string { return elapsedBetween(start, end); }
  tokens(execution: { promptTokens: number | string; completionTokens: number | string }): string {
    return `${formatTokens(execution.promptTokens)} / ${formatTokens(execution.completionTokens)}`;
  }
  cost(value: number | string): string { return formatCost(value); }
  short(value: string | null): string { return shortId(value); }

  private handleEvent(event: ExecutionRealtimeEvent): void {
    if (event.type === 'ExecutionUpdated') {
      this.announcement.set(`Execution ${shortId(event.executionId)} is now ${event.status} (${event.outcome}).`);
    } else {
      this.announcement.set(`Approval requested for execution ${shortId(event.executionId)}.`);
    }
  }
}
