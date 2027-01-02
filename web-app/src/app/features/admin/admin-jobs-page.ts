import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, RouterLink } from '@angular/router';
import { AdminJobResponse } from '../../core/api/generated/models/admin-job-response';
import { formatDateTime, shortId } from '../../shared/format';
import { StatusChipComponent } from '../../shared/status-chip';
import { AdminJobsStore, JobStatusFilter } from './admin-jobs.store';

@Component({
  selector: 'app-admin-jobs-page',
  imports: [RouterLink, StatusChipComponent],
  template: `
    <header class="view-heading">
      <div>
        <p class="eyebrow">OPERATIONS</p>
        <h1>Jobs</h1>
        <p class="subheading">Inspect the job queue and replay dead-lettered or failed jobs. Every replay is audited and resumes from recorded step results.</p>
      </div>
      <div class="heading-meta">
        <span class="record-count" data-testid="jobs-total">{{ totalLabel() }}</span>
      </div>
    </header>

    <section class="panel filter-bar" aria-label="Job filters">
      <label class="field">Status
        <select name="status" data-testid="job-status-filter" [value]="store.status()" (change)="onStatusChange($event)">
          @for (option of statusOptions; track option.value) { <option [value]="option.value">{{ option.label }}</option> }
        </select>
      </label>
      @if (store.status()) {
        <button class="btn small" type="button" data-testid="clear-job-filter" (click)="clearFilter()">Clear filter</button>
      }
    </section>

    @if (store.loading()) {
      <div class="table-scroll skeleton-table" role="status" aria-busy="true" aria-label="Loading jobs">
        @for (row of [1, 2, 3]; track row) {
          <div class="skeleton-row"><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div></div>
        }
      </div>
    } @else if (store.error()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Jobs could not be loaded</strong>
        <span>Check your connection and try again.</span>
        <button class="btn small" type="button" (click)="reload()">Try again</button>
      </div>
    } @else if (store.items().length === 0) {
      <div class="state-box" role="status">
        <span class="state-mark" aria-hidden="true">-</span>
        <strong>{{ emptyTitle() }}</strong>
        <span>{{ emptyHint() }}</span>
        @if (store.status()) { <button class="btn small" type="button" (click)="clearFilter()">Show all jobs</button> }
      </div>
    } @else {
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th scope="col">Status</th><th scope="col">Type</th><th scope="col">Attempts</th><th scope="col">Replays</th>
              <th scope="col">Last error</th><th scope="col">Correlation</th><th scope="col">Execution</th>
              <th scope="col">Created</th><th scope="col">Dead-lettered</th><th scope="col"><span class="sr-only">Replay</span></th>
            </tr>
          </thead>
          <tbody>
            @for (job of store.items(); track job.id) {
              <tr data-testid="job-row" [attr.data-job-id]="job.id">
                <td><span data-testid="job-status"><app-status-chip [status]="job.status" /></span></td>
                <td class="primary-cell">{{ job.type }}</td>
                <td data-testid="job-attempts">{{ job.attempts }} / {{ job.maxAttempts }}</td>
                <td data-testid="job-replays">{{ job.replayCount }} / {{ job.maxReplays }}</td>
                <td class="mono" data-testid="job-last-error">{{ job.lastError ?? '-' }}</td>
                <td class="mono">{{ short(job.correlationId) }}</td>
                <td>
                  @if (job.executionId) {
                    <a class="link mono" data-testid="job-execution-link" [routerLink]="['/executions', job.executionId]">{{ short(job.executionId) }}</a>
                  } @else {
                    <span class="muted">-</span>
                  }
                </td>
                <td>{{ formatDate(job.createdAt) }}</td>
                <td>{{ formatDate(job.deadLetteredAt) }}</td>
                <td>
                  @if (canReplay(job)) {
                    <button class="btn small" type="button" data-testid="replay-job"
                      [disabled]="store.replaying() || atReplayLimit(job)"
                      [attr.title]="atReplayLimit(job) ? 'Replay limit reached' : 'Replay this job'"
                      (click)="startReplay(job)">Replay</button>
                  } @else {
                    <span class="muted">-</span>
                  }
                </td>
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

    @if (confirmJob(); as job) {
      <div class="confirm-layer" data-testid="replay-backdrop" (click)="onBackdrop($event)">
        <div class="confirm-dialog" role="alertdialog" aria-modal="true" aria-labelledby="replay-title" data-testid="replay-dialog" (click)="$event.stopPropagation()">
          <h3 id="replay-title">Replay {{ job.type }} job?</h3>
          <p class="confirm-copy">Replaying re-queues this job and resumes its recorded execution from the last completed step. Completed write actions and recorded costs are not repeated, and the replay is written to the audit log linked to the original attempt.</p>
          <dl class="confirm-summary">
            <div><dt>Job</dt><dd class="mono">{{ job.id }}</dd></div>
            <div><dt>Status</dt><dd data-testid="replay-dialog-status">{{ job.status }}</dd></div>
            <div><dt>Attempts</dt><dd>{{ job.attempts }} / {{ job.maxAttempts }}</dd></div>
            <div><dt>Replays</dt><dd>{{ job.replayCount }} / {{ job.maxReplays }}</dd></div>
            <div><dt>Last error</dt><dd data-testid="replay-dialog-error">{{ job.lastError ?? '-' }}</dd></div>
            <div><dt>Correlation</dt><dd class="mono">{{ job.correlationId }}</dd></div>
          </dl>
          @if (replayError()) {
            <p class="error-banner" role="alert" data-testid="replay-error">{{ replayError() }}</p>
          }
          <div class="confirm-actions">
            <button class="btn small" type="button" data-testid="cancel-replay" [disabled]="store.replaying()" (click)="cancelReplay()">Cancel</button>
            <button class="btn small primary" type="button" data-testid="confirm-replay" [disabled]="store.replaying()" (click)="confirmReplay()">{{ store.replaying() ? 'Replaying...' : 'Confirm replay' }}</button>
          </div>
        </div>
      </div>
    }
    <div class="sr-only" role="status" aria-live="polite" data-testid="jobs-announcement">{{ announcement() }}</div>
  `,
  styles: [`
    :host { display:block; }
    .heading-meta { display:flex; align-items:center; gap:.8rem; }
    .skeleton-table { padding:.9rem 1rem; display:grid; gap:.9rem; }
    .skeleton-row { display:grid; grid-template-columns:1fr 1.4fr .6fr; gap:1rem; align-items:center; }
    .skeleton-row .skeleton-line.short { width:70%; }
    .pager { display:flex; align-items:center; justify-content:space-between; gap:1rem; margin-top:.75rem; font-size:.76rem; }
    .pager-actions { display:flex; gap:.45rem; }
    .confirm-layer { position:fixed; inset:0; z-index:20; display:grid; place-items:center; padding:1.25rem; background:rgba(5,10,12,.72); }
    .confirm-dialog { width:min(34rem,100%); display:grid; gap:.85rem; padding:1.2rem 1.25rem; border:1px solid var(--border); border-radius:.7rem; background:var(--surface); box-shadow:0 20px 50px rgba(0,0,0,.4); }
    .confirm-dialog h3 { margin:0; font-size:1.05rem; }
    .confirm-copy { margin:0; color:var(--text-secondary); font-size:.8rem; line-height:1.5; }
    .confirm-summary { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:.6rem; margin:0; padding:.65rem .75rem; border:1px solid var(--border); border-radius:.45rem; background:var(--surface-raised); }
    .confirm-summary dt { margin:0 0 .15rem; color:var(--text-muted); font-size:.62rem; font-weight:700; letter-spacing:.06em; text-transform:uppercase; }
    .confirm-summary dd { margin:0; color:var(--text-secondary); font-size:.78rem; overflow-wrap:anywhere; }
    .confirm-actions { display:flex; justify-content:flex-end; gap:.55rem; }
    .error-banner { margin:0; padding:.6rem .75rem; border:1px solid color-mix(in srgb, var(--danger) 40%, transparent); border-radius:.45rem; color:var(--danger); background:var(--danger-soft); font-size:.78rem; }
    @media(max-width:560px) { .heading-meta { align-items:flex-start; flex-direction:column; gap:.4rem; } .confirm-summary { grid-template-columns:1fr; } }
  `]
})
export class AdminJobsPage implements OnInit {
  readonly store = inject(AdminJobsStore);
  private readonly router = inject(Router);
  readonly announcement = signal<string | null>(null);
  readonly confirmJob = signal<AdminJobResponse | null>(null);
  readonly replayError = signal<string | null>(null);

  readonly statusOptions: ReadonlyArray<{ value: JobStatusFilter; label: string }> = [
    { value: '', label: 'All statuses' },
    { value: 'DeadLetter', label: 'DeadLetter' },
    { value: 'Failed', label: 'Failed' },
    { value: 'Queued', label: 'Queued' },
    { value: 'Running', label: 'Running' },
    { value: 'Succeeded', label: 'Succeeded' },
  ];

  readonly totalLabel = computed(() => {
    const total = this.store.total();
    return `${total} job${total === 1 ? '' : 's'}`;
  });
  readonly emptyTitle = computed(() =>
    this.store.status() === 'DeadLetter' ? 'No dead-letter jobs' : 'No jobs match this filter');
  readonly emptyHint = computed(() =>
    this.store.status() === 'DeadLetter'
      ? 'Poison or exhausted jobs appear here with their last error and attempt count.'
      : 'Try another status or show all jobs.');

  ngOnInit(): void {
    const requested = this.router.parseUrl(this.router.url).queryParams['status'];
    if (typeof requested === 'string' && this.statusOptions.some(option => option.value === requested)) {
      void this.store.applyStatus(requested as JobStatusFilter);
    } else {
      void this.store.load(1);
    }
  }

  onStatusChange(event: Event): void {
    const value = (event.target as HTMLSelectElement).value as JobStatusFilter;
    void this.store.applyStatus(value);
  }

  clearFilter(): void {
    void this.store.applyStatus('');
  }

  reload(): void {
    void this.store.load(this.store.page());
  }

  canReplay(job: AdminJobResponse): boolean {
    return job.status === 'DeadLetter' || job.status === 'Failed';
  }

  atReplayLimit(job: AdminJobResponse): boolean {
    return Number(job.replayCount) >= Number(job.maxReplays);
  }

  startReplay(job: AdminJobResponse): void {
    if (!this.canReplay(job) || this.atReplayLimit(job) || this.store.replaying()) return;
    this.replayError.set(null);
    this.confirmJob.set(job);
  }

  cancelReplay(): void {
    if (this.store.replaying()) return;
    this.confirmJob.set(null);
    this.replayError.set(null);
  }

  onBackdrop(event: Event): void {
    if (event.target === event.currentTarget) this.cancelReplay();
  }

  async confirmReplay(): Promise<void> {
    const job = this.confirmJob();
    if (!job || this.store.replaying()) return;
    this.replayError.set(null);
    try {
      await this.store.replay(job.id);
      this.confirmJob.set(null);
      this.announcement.set(`Job ${shortId(job.id)} was replayed and re-queued.`);
    } catch (error) {
      this.replayError.set(this.replayErrorMessage(error));
    }
  }

  formatDate(value: string | null): string { return formatDateTime(value); }
  short(value: string | null): string { return shortId(value); }

  private replayErrorMessage(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      const detail = typeof error.error?.detail === 'string' ? error.error.detail : null;
      const title = typeof error.error?.title === 'string' ? error.error.title : null;
      if (error.status === 409) return detail ?? 'The job can no longer be replayed. It may already be queued or have reached its replay limit.';
      if (error.status === 404) return 'The job is no longer available in this workspace.';
      if (detail) return detail;
      if (title) return title;
    }
    return 'The job could not be replayed. Try again.';
  }
}
