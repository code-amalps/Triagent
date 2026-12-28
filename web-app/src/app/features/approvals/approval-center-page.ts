import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { ApprovalDetailResponse } from '../../core/api/generated/models/approval-detail-response';
import { ApprovalResponse } from '../../core/api/generated/models/approval-response';
import { AuthStore } from '../../core/auth/auth.store';
import { ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';
import { formatDateTime, shortId } from '../../shared/format';
import { RedactedJsonPipe, redactSensitiveText } from '../../shared/redacted-json.pipe';
import { StatusChipComponent } from '../../shared/status-chip';
import { ApprovalCenterStore, ApprovalStatusFilter } from './approval-center.store';

type DecisionKind = 'approve' | 'reject';

const terminalExecutionStatuses = ['Succeeded', 'Failed', 'Abstained', 'Cancelled'];

@Component({
  selector: 'app-approval-center-page',
  imports: [RouterLink, StatusChipComponent, RedactedJsonPipe],
  template: `
    <header class="view-heading">
      <div>
        <p class="eyebrow">SAFETY</p>
        <h1>Approvals</h1>
        <p class="subheading">Review actions that require a human decision before the agent can execute them.</p>
      </div>
      <div class="heading-meta">
        <span class="live-label"><span class="live-dot" [class.on]="realtime.state() === 'connected'"></span>{{ connectionLabel() }}</span>
        <span class="record-count" data-testid="queue-total">{{ totalLabel() }}</span>
      </div>
    </header>

    <section class="panel filter-bar" aria-label="Approval filters">
      <label class="field">Status
        <select name="status" [value]="store.status()" (change)="onStatusChange($event)">
          @for (option of statusOptions; track option.value) { <option [value]="option.value">{{ option.label }}</option> }
        </select>
      </label>
      @if (store.status() !== 'Pending') {
        <button class="btn small" type="button" data-testid="show-pending" (click)="resetStatus()">Show pending</button>
      }
    </section>

    @if (store.loading()) {
      <div class="table-scroll skeleton-table" role="status" aria-busy="true" aria-label="Loading approvals">
        @for (row of [1, 2, 3]; track row) {
          <div class="skeleton-row"><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line short"></div></div>
        }
      </div>
    } @else if (store.error()) {
      <div class="state-box" role="alert">
        <span class="state-mark" aria-hidden="true">!</span>
        <strong>Approvals could not be loaded</strong>
        <span>Check your connection and try again.</span>
        <button class="btn small" type="button" (click)="reload()">Try again</button>
      </div>
    } @else if (store.items().length === 0) {
      <div class="state-box" role="status">
        <span class="state-mark" aria-hidden="true">-</span>
        <strong>{{ emptyTitle() }}</strong>
        <span>{{ emptyHint() }}</span>
        @if (store.status() !== 'Pending') { <button class="btn small" type="button" (click)="resetStatus()">Show pending</button> }
      </div>
    } @else {
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th scope="col">Action</th><th scope="col">Risk</th><th scope="col">Status</th><th scope="col">Rationale</th>
              <th scope="col">Requested</th><th scope="col">Expires</th><th scope="col">Execution</th><th scope="col"><span class="sr-only">Review</span></th>
            </tr>
          </thead>
          <tbody>
            @for (approval of store.items(); track approval.id) {
              <tr data-testid="approval-row" [attr.data-approval-id]="approval.id" [class.selected-row]="store.selectedId() === approval.id">
                <td class="primary-cell">{{ approval.toolName }}</td>
                <td><span [class]="'risk ' + riskTone(approval.riskLevel)">{{ approval.riskLevel }}</span></td>
                <td><app-status-chip [status]="displayStatus(approval)" /></td>
                <td class="reason-cell">{{ approval.reason }}</td>
                <td>{{ formatDate(approval.requestedAt) }}</td>
                <td>{{ formatDate(approval.expiresAt) }}</td>
                <td><a class="link mono" [routerLink]="['/executions', approval.executionId]">{{ short(approval.executionId) }}</a></td>
                <td><button class="btn small" type="button" data-testid="review-approval" (click)="open(approval.id)">Review</button></td>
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

    @if (store.selectedId()) {
      <div class="drawer-backdrop" data-testid="drawer-backdrop" (click)="onBackdrop($event)">
        <aside class="approval-drawer" role="dialog" aria-modal="true" aria-labelledby="approval-drawer-title" data-testid="approval-drawer" (keydown.escape)="onEscape()">
          <header class="drawer-head">
            <div>
              <p class="eyebrow">APPROVAL REVIEW</p>
              <h2 id="approval-drawer-title" data-testid="drawer-title">{{ store.detail()?.toolName ?? 'Approval details' }}</h2>
            </div>
            <button class="btn small" type="button" data-testid="close-drawer" aria-label="Close approval details" [disabled]="store.deciding()" (click)="closeDrawer()">Close</button>
          </header>

          <div class="drawer-body">
            @if (store.detailLoading() && !store.detail()) {
              <div class="skeleton-stack" role="status" aria-busy="true" aria-label="Loading approval details">
                <div class="skeleton-line short"></div><div class="skeleton-line"></div><div class="skeleton-line"></div><div class="skeleton-line wide"></div>
              </div>
            } @else if (store.detailError() && !store.detail()) {
              <div class="state-box compact" role="alert">
                <span class="state-mark" aria-hidden="true">!</span>
                <strong>Approval details could not be loaded</strong>
                <span>It may not exist, or it belongs to another workspace.</span>
                <button class="btn small" type="button" (click)="store.refreshDetail()">Try again</button>
              </div>
            } @else if (store.detail(); as detail) {
              <div class="drawer-status-row">
                <span data-testid="drawer-risk" [class]="'risk ' + riskTone(detail.riskLevel)">{{ detail.riskLevel }}</span>
                <app-status-chip data-testid="drawer-status" [status]="displayStatus(detail)" />
                <span class="hash mono">Args hash {{ detail.argsHash }}</span>
              </div>
              <p class="approval-reason" data-testid="drawer-rationale">{{ detail.reason }}</p>

              <dl class="detail-grid">
                <div><dt>Policy rules triggered</dt><dd data-testid="drawer-policy-rules">{{ detail.policyRuleIds.join(', ') || '-' }}</dd></div>
                <div><dt>Requested</dt><dd>{{ formatDate(detail.requestedAt) }}</dd></div>
                <div><dt>Expires</dt><dd>{{ formatDate(detail.expiresAt) }}</dd></div>
                <div><dt>Execution status</dt><dd><app-status-chip data-testid="drawer-execution-status" [status]="detail.executionStatus" /> <span class="muted" data-testid="drawer-execution-outcome">{{ detail.executionOutcome }}</span></dd></div>
                <div><dt>Correlation</dt><dd class="mono">{{ detail.executionCorrelationId }}</dd></div>
                <div><dt>Initiated by</dt><dd class="mono">{{ detail.initiatedByUserId ? short(detail.initiatedByUserId) : 'Webhook / system' }}</dd></div>
              </dl>

              <section class="drawer-section">
                <h3>Proposed arguments</h3>
                <p class="section-hint">The exact arguments the agent will send if approved. Emails and phone numbers are masked in this view.</p>
                <pre class="code-block" data-testid="approval-args">{{ detail.proposedArgs | redactedJson }}</pre>
              </section>

              <section class="drawer-section">
                <h3>Ticket and customer context</h3>
                <dl class="detail-grid">
                  <div><dt>Ticket</dt><dd><a class="link" [routerLink]="['/tickets', detail.ticketId]">{{ detail.ticketSubject }}</a></dd></div>
                  <div><dt>Category / priority</dt><dd>{{ detail.ticketCategory ?? '-' }} / {{ detail.ticketPriority ?? '-' }}</dd></div>
                  <div><dt>Ticket status</dt><dd>{{ detail.ticketStatus }}</dd></div>
                  <div><dt>Customer</dt><dd>{{ redact(detail.ticketCustomerEmail) }}</dd></div>
                </dl>
                <pre class="code-block" data-testid="approval-context">{{ detail.customerContext | redactedJson }}</pre>
              </section>

              @if (decisionRecorded(detail)) {
                <section class="drawer-section decision-summary" data-testid="decision-summary">
                  <h3>Decision</h3>
                  <dl class="detail-grid">
                    <div><dt>Status</dt><dd>{{ displayStatus(detail) }}</dd></div>
                    <div><dt>Decided</dt><dd>{{ formatDate(detail.decidedAt) }}</dd></div>
                    <div><dt>Decided by</dt><dd class="mono">{{ detail.decidedByUserId ? short(detail.decidedByUserId) : '-' }}</dd></div>
                    <div><dt>Note</dt><dd data-testid="drawer-decision-note">{{ detail.decisionNote ?? '-' }}</dd></div>
                  </dl>
                </section>
              }

              @if (detail.status === 'Pending' && !detail.expired && !executionTerminal(detail.executionStatus)) {
                @if (isOwnExecution()) {
                  <p class="notice warning" data-testid="four-eyes-notice">You initiated this execution. Four-eyes policy requires a different approver to decide this approval.</p>
                }
                @if (auth.hasRole('Approver')) {
                  <div class="decision-actions">
                    <button class="btn primary" type="button" data-testid="approve-approval" [disabled]="store.deciding() || isOwnExecution()" (click)="startDecision('approve')">Approve</button>
                    <button class="btn danger" type="button" data-testid="reject-approval" [disabled]="store.deciding() || isOwnExecution()" (click)="startDecision('reject')">Reject</button>
                  </div>
                }
              } @else if (detail.status === 'Pending' && detail.expired) {
                <p class="notice" data-testid="expired-notice">This approval has expired and can no longer be decided.</p>
              } @else if (detail.status === 'Pending' && executionTerminal(detail.executionStatus)) {
                <p class="notice" data-testid="inactive-notice">The execution is no longer active; this approval cannot be decided.</p>
              }
            }
          </div>

          @if (confirmKind(); as kind) {
            <div class="confirm-layer">
              <div class="confirm-dialog" role="alertdialog" aria-modal="true" aria-labelledby="confirm-title" data-testid="confirm-dialog">
                <h3 id="confirm-title" data-testid="confirm-title">{{ kind === 'approve' ? 'Approve ' + (store.detail()?.toolName ?? 'action') + '?' : 'Reject ' + (store.detail()?.toolName ?? 'action') + '?' }}</h3>
                @if (store.detail(); as detail) {
                  <p class="confirm-copy">
                    @if (kind === 'approve') {
                      Approving lets the agent execute this action once. Policy, approval hash and expiry are re-checked before the tool runs.
                    } @else {
                      Rejecting blocks this action. The execution will escalate without running the tool.
                    }
                  </p>
                  <dl class="confirm-summary">
                    <div><dt>Risk</dt><dd>{{ detail.riskLevel }}</dd></div>
                    <div><dt>Args hash</dt><dd class="mono">{{ short(detail.argsHash, 16) }}</dd></div>
                  </dl>
                }
                <label class="field" for="decision-note">{{ kind === 'approve' ? 'Decision note (optional)' : 'Rejection note (required)' }}
                  <textarea id="decision-note" data-testid="decision-note" rows="3" maxlength="2000" [value]="note()" (input)="onNoteInput($event)"
                    [placeholder]="kind === 'reject' ? 'Explain why this action is rejected' : 'Add context for the audit trail'"></textarea>
                </label>
                @if (kind === 'reject' && note().trim().length === 0) {
                  <p class="field-hint" data-testid="note-required">A rejection note is required.</p>
                }
                @if (decisionError()) {
                  <p class="error-banner" role="alert" data-testid="decision-error">{{ decisionError() }}</p>
                }
                <div class="confirm-actions">
                  <button class="btn small" type="button" data-testid="cancel-decision" [disabled]="store.deciding()" (click)="cancelDecision()">Cancel</button>
                  <button class="btn small" type="button" data-testid="confirm-decision" [class.primary]="kind === 'approve'" [class.danger]="kind === 'reject'"
                    [disabled]="!canConfirm()" (click)="submitDecision()">{{ store.deciding() ? 'Submitting...' : kind === 'approve' ? 'Confirm approve' : 'Confirm reject' }}</button>
                </div>
              </div>
            </div>
          }
        </aside>
      </div>
    }
    <div class="sr-only" role="status" aria-live="polite" data-testid="live-announcement">{{ store.liveAnnouncement() }}</div>
  `,
  styles: []
})
export class ApprovalCenterPage implements OnInit, OnDestroy {
  readonly store = inject(ApprovalCenterStore);
  readonly realtime = inject(ExecutionRealtimeService);
  readonly auth = inject(AuthStore);

  readonly statusOptions: ReadonlyArray<{ value: ApprovalStatusFilter; label: string }> = [
    { value: 'Pending', label: 'Pending' },
    { value: 'Approved', label: 'Approved' },
    { value: 'Rejected', label: 'Rejected' },
    { value: 'Expired', label: 'Expired' },
    { value: 'Superseded', label: 'Superseded' },
    { value: '', label: 'All statuses' },
  ];

  readonly confirmKind = signal<DecisionKind | null>(null);
  readonly note = signal('');
  readonly decisionError = signal<string | null>(null);

  readonly canDecide = computed(() => {
    const detail = this.store.detail();
    return !!detail
      && detail.status === 'Pending'
      && !detail.expired
      && !this.executionTerminal(detail.executionStatus)
      && this.auth.hasRole('Approver')
      && !this.isOwnExecution();
  });
  readonly isOwnExecution = computed(() => {
    const detail = this.store.detail();
    const userId = this.auth.user()?.userId;
    return !!detail?.initiatedByUserId && !!userId && detail.initiatedByUserId === userId;
  });
  readonly canConfirm = computed(() => {
    const kind = this.confirmKind();
    if (!kind || this.store.deciding()) return false;
    const value = this.note().trim();
    if (value.length > 2000) return false;
    return kind === 'approve' || value.length > 0;
  });
  readonly connectionLabel = computed(() => {
    switch (this.realtime.state()) {
      case 'connected': return 'Live updates connected';
      case 'connecting': return 'Connecting...';
      case 'reconnecting': return 'Reconnecting...';
      default: return 'Live updates offline';
    }
  });
  readonly totalLabel = computed(() => {
    const total = this.store.total();
    return `${total} approval${total === 1 ? '' : 's'}`;
  });
  readonly emptyTitle = computed(() =>
    this.store.status() === 'Pending' ? 'No pending approvals' : 'No approvals match this filter');
  readonly emptyHint = computed(() =>
    this.store.status() === 'Pending'
      ? 'When an execution proposes a sensitive action it will appear here for review.'
      : 'Try another status or show pending approvals.');

  ngOnInit(): void {
    void this.store.load(1);
  }

  ngOnDestroy(): void {
    this.store.dispose();
  }

  onStatusChange(event: Event): void {
    const value = (event.target as HTMLSelectElement).value as ApprovalStatusFilter;
    void this.store.applyStatus(value);
  }

  resetStatus(): void {
    void this.store.applyStatus('Pending');
  }

  reload(): void {
    void this.store.load(this.store.page());
  }

  open(id: string): void {
    this.decisionError.set(null);
    this.confirmKind.set(null);
    this.note.set('');
    void this.store.open(id);
  }

  closeDrawer(): void {
    if (this.store.deciding()) return;
    this.confirmKind.set(null);
    this.decisionError.set(null);
    this.note.set('');
    this.store.close();
  }

  onBackdrop(event: MouseEvent): void {
    if (event.target !== event.currentTarget || this.confirmKind()) return;
    this.closeDrawer();
  }

  onEscape(): void {
    if (this.confirmKind()) this.cancelDecision();
    else this.closeDrawer();
  }

  startDecision(kind: DecisionKind): void {
    if (!this.canDecide() || this.store.deciding()) return;
    this.decisionError.set(null);
    this.note.set('');
    this.confirmKind.set(kind);
    setTimeout(() => document.getElementById('decision-note')?.focus());
  }

  cancelDecision(): void {
    if (this.store.deciding()) return;
    this.confirmKind.set(null);
    this.decisionError.set(null);
    this.note.set('');
  }

  onNoteInput(event: Event): void {
    this.note.set((event.target as HTMLTextAreaElement).value);
  }

  async submitDecision(): Promise<void> {
    const kind = this.confirmKind();
    if (!kind || !this.canConfirm()) return;
    this.decisionError.set(null);
    try {
      const ok = kind === 'approve' ? await this.store.approve(this.note()) : await this.store.reject(this.note());
      if (ok) {
        this.confirmKind.set(null);
        this.note.set('');
      } else {
        this.decisionError.set('The decision could not be submitted. Try again.');
      }
    } catch (error) {
      this.decisionError.set(this.decisionErrorMessage(error, kind));
    }
  }

  displayStatus(item: { status: string; expired: boolean }): string {
    if (item.status === 'Pending' && item.expired) return 'Expired';
    return item.status;
  }

  decisionRecorded(detail: ApprovalDetailResponse): boolean {
    return detail.status !== 'Pending';
  }

  executionTerminal(status: string): boolean {
    return terminalExecutionStatuses.includes(status);
  }

  formatDate(value: string | null): string { return formatDateTime(value); }
  short(value: string | null, length = 8): string { return shortId(value, length); }
  redact(value: string | null): string { return redactSensitiveText(value ?? '-'); }
  riskTone(risk: string): string {
    if (risk === 'WriteHigh') return 'danger';
    if (risk === 'WriteMedium') return 'warning';
    if (risk === 'WriteLow') return 'info';
    return 'neutral';
  }

  private decisionErrorMessage(error: unknown, kind: DecisionKind): string {
    const verb = kind === 'approve' ? 'approved' : 'rejected';
    if (error instanceof HttpErrorResponse) {
      if (error.status === 403) return 'Four-eyes policy requires a different user to decide this approval.';
      if (error.status === 404) return 'The approval is no longer available in this workspace.';
      if (error.status === 409) return `The approval could not be ${verb}. It may have expired, already been decided, or its execution is no longer active.`;
    }
    return `The approval could not be ${verb}. Try again.`;
  }
}
