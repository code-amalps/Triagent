import { Component } from '@angular/core';
import { MatCardModule } from '@angular/material/card';

@Component({
  selector: 'app-dashboard-page',
  imports: [MatCardModule],
  template: `
    <header class="page-heading"><div><p class="eyebrow">OVERVIEW</p><h1>Dashboard</h1><p class="subheading">A quick read on support activity in this workspace.</p></div><span class="date-label">Workspace overview</span></header>
    <p class="preview-note">Summary metrics will appear here when execution and analytics feeds are connected.</p>
    <section class="kpi-grid" aria-label="Support overview">
      @for (metric of metrics; track metric.label) {
        <mat-card class="kpi-card"><mat-card-content><div class="metric-label">{{ metric.label }} <span>{{ metric.context }}</span></div><strong class="metric-value">{{ metric.value }}</strong><div class="metric-note">{{ metric.note }}</div></mat-card-content></mat-card>
      }
    </section>
    <section class="lower-grid">
      <mat-card class="panel"><mat-card-header><mat-card-title>Recent executions</mat-card-title><mat-card-subtitle>Agent runs will appear here as they are processed.</mat-card-subtitle></mat-card-header>
        <mat-card-content><div class="empty-state"><span class="empty-mark" aria-hidden="true">↗</span><strong>No executions yet</strong><p>Start with a ticket to see its progress and audit trail.</p><a href="/tickets">Open tickets <span aria-hidden="true">→</span></a></div></mat-card-content>
      </mat-card>
      <mat-card class="panel approvals"><mat-card-header><mat-card-title>Approvals waiting</mat-card-title><mat-card-subtitle>Human review keeps sensitive actions in check.</mat-card-subtitle></mat-card-header>
        <mat-card-content><div class="approval-state"><span class="approval-icon" aria-hidden="true">•</span><div><strong>Approval feed not connected</strong><p>Pending decisions will show here when the API is available.</p></div></div></mat-card-content>
      </mat-card>
    </section>
  `,
  styles: [`
    :host { display:block; }.page-heading { display:flex; justify-content:space-between; align-items:flex-end; gap:1rem; margin:0 0 .6rem; }.eyebrow { margin:0 0 .45rem; color:var(--accent); font-size:.66rem; font-weight:700; letter-spacing:.12em; }h1 { margin:0; font-size:1.8rem; letter-spacing:-.045em; }.subheading { margin:.5rem 0 0; color:var(--text-secondary); font-size:.86rem; }.date-label { color:var(--text-muted); font-size:.73rem; padding:.45rem .65rem; border:1px solid var(--border); border-radius:.4rem; }.preview-note { margin:0 0 1.15rem; color:var(--text-muted); font-size:.72rem; }
    .kpi-grid { display:grid; grid-template-columns:repeat(3,minmax(0,1fr)); gap:.85rem; }.kpi-card,.panel { background:var(--surface)!important; border:1px solid var(--border); box-shadow:none!important; color:var(--text-primary); }.kpi-card mat-card-content { padding:1rem; }.metric-label { display:flex; justify-content:space-between; color:var(--text-secondary); font-size:.77rem; }.metric-label span { color:var(--text-muted); font-size:.67rem; }.metric-value { display:block; margin:1.1rem 0 .55rem; font-size:1.75rem; font-weight:600; letter-spacing:-.05em; }.metric-note { color:var(--text-muted); font-size:.7rem; }.lower-grid { display:grid; grid-template-columns:1.4fr 1fr; gap:.85rem; margin-top:.85rem; }.panel { min-height:16rem; }.panel mat-card-header { padding:1.1rem 1.1rem .4rem; }.panel mat-card-title { font-size:.95rem; font-weight:600; }.panel mat-card-subtitle { margin-top:.35rem; color:var(--text-muted); font-size:.75rem; }.panel mat-card-content { padding:1rem; }.empty-state { min-height:9rem; display:flex; flex-direction:column; align-items:flex-start; justify-content:center; gap:.35rem; border-top:1px solid var(--border); color:var(--text-primary); }.empty-state p,.approval-state p { margin:0; color:var(--text-muted); font-size:.76rem; }.empty-state a { margin-top:.5rem; color:var(--accent); font-size:.78rem; text-decoration:none; }.empty-mark { color:var(--accent); }.approval-state { display:flex; gap:.8rem; align-items:center; min-height:9rem; border-top:1px solid var(--border); font-size:.83rem; }.approval-icon { display:grid; place-items:center; width:2rem; height:2rem; border-radius:50%; color:var(--good); background:var(--good-soft); }
    @media(max-width:900px) { .kpi-grid { grid-template-columns:repeat(2,minmax(0,1fr)); }.lower-grid { grid-template-columns:1fr; } }
    @media(max-width:480px) { .kpi-grid { grid-template-columns:1fr; }.page-heading { align-items:flex-start; flex-direction:column; } }
  `]
})
export class DashboardPage {
  readonly metrics = [
    { label: 'Outcomes', value: '—', context: 'This period', note: 'No execution data yet' },
    { label: 'Auto-resolve rate', value: '—', context: 'This period', note: 'Calculated after runs complete' },
    { label: 'Pending approvals', value: '—', context: 'Current', note: 'Approval feed is not connected' },
    { label: 'Blocked actions', value: '—', context: 'This period', note: 'Safety events will be counted here' },
    { label: 'Average latency', value: '—', context: 'This period', note: 'Measured when execution is available' },
    { label: 'Model cost', value: '—', context: 'This period', note: 'Usage tracking is not connected yet' },
  ] as const;
}
