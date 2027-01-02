import { Component, computed, input } from '@angular/core';

export type StatusTone = 'good' | 'warning' | 'danger' | 'info' | 'neutral';

const tones: Readonly<Record<string, StatusTone>> = {
  Enabled: 'good', Active: 'good', Resolved: 'good', Succeeded: 'good', Approved: 'good', Completed: 'good', Sent: 'good',
  AwaitingApproval: 'warning', Triaging: 'warning', Paused: 'warning', Abstained: 'warning', Pending: 'warning',
  Queued: 'warning', Expired: 'warning', Reconnecting: 'warning',
  Inactive: 'danger', Escalated: 'danger', Failed: 'danger', DeadLetter: 'danger', Rejected: 'danger',
  Running: 'info', New: 'info', Connecting: 'info',
  Cancelled: 'neutral', Skipped: 'neutral', Superseded: 'neutral', None: 'neutral', Disconnected: 'neutral',
};

export function statusTone(value: string): StatusTone {
  return tones[value] ?? 'neutral';
}

@Component({
  selector: 'app-status-chip',
  template: `<span class="chip" [class]="'chip ' + tone()">{{ status() }}</span>`,
  styles: [`
    :host { display:inline-flex; }
    .chip { display:inline-flex; align-items:center; padding:.22rem .52rem; border:1px solid var(--border); border-radius:99px; color:var(--text-secondary); background:var(--surface-raised); font-size:.68rem; font-weight:600; line-height:1.1; white-space:nowrap; }
    .chip.good { color:var(--good); border-color:color-mix(in srgb,var(--good) 35%,transparent); background:var(--good-soft); }
    .chip.warning { color:var(--warning); border-color:color-mix(in srgb,var(--warning) 35%,transparent); background:color-mix(in srgb,var(--warning) 10%,transparent); }
    .chip.danger { color:var(--danger); border-color:color-mix(in srgb,var(--danger) 35%,transparent); background:var(--danger-soft); }
    .chip.info { color:var(--accent); border-color:color-mix(in srgb,var(--accent) 35%,transparent); background:var(--accent-soft); }
  `]
})
export class StatusChipComponent {
  readonly status = input.required<string>();
  readonly tone = computed(() => statusTone(this.status()));
}
