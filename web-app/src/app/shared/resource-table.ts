import { Component, Input } from '@angular/core';

export interface TableRow {
  readonly key: string;
  readonly cells: ReadonlyArray<string>;
}

@Component({
  selector: 'app-resource-table',
  template: `
    <div class="table-wrap">
      @if (loading) {
        <div class="loading-state" role="status" aria-busy="true"><span></span><span></span><span></span>Loading records</div>
      } @else if (error) {
        <div class="empty-state" role="alert"><span class="empty-mark" aria-hidden="true">!</span><h2>Records could not be loaded</h2><p>Check your connection and try again.</p></div>
      } @else if (rows.length === 0) {
        <div class="empty-state" role="status"><span class="empty-mark" aria-hidden="true">—</span><h2>No records yet</h2><p>New records for this workspace will appear here.</p></div>
      } @else {
        <table>
          <thead><tr>@for (column of columns; track column) { <th scope="col">{{ column }}</th> }</tr></thead>
          <tbody>@for (row of rows; track row.key) { <tr>@for (cell of row.cells; track $index) { <td>@if (isStatus(cell)) { <span class="status-chip" [class.good]="cell === 'Enabled' || cell === 'Active' || cell === 'Resolved'" [class.warning]="cell === 'AwaitingApproval' || cell === 'Triaging'" [class.danger]="cell === 'Inactive' || cell === 'Paused' || cell === 'Escalated' || cell === 'Failed'">{{ cell }}</span> } @else { {{ cell }} }</td> }</tr> }</tbody>
        </table>
      }
    </div>
  `,
  styles: [`
    :host { display:block; }.table-wrap { overflow-x:auto; border:1px solid var(--border); border-radius:.65rem; background:var(--surface); }
    table { width:100%; border-collapse:collapse; text-align:left; min-width:570px; }
    th { padding:.75rem 1rem; color:var(--text-muted); font-size:.67rem; font-weight:700; letter-spacing:.08em; text-transform:uppercase; background:var(--surface-raised); }
    td { padding:.9rem 1rem; border-top:1px solid var(--border); color:var(--text-secondary); font-size:.81rem; }
    td:first-child { color:var(--text-primary); font-weight:600; } tr:hover td { background:var(--row-hover); }
    .loading-state,.empty-state { min-height:13rem; display:flex; align-items:center; justify-content:center; gap:.6rem; color:var(--text-muted); font-size:.82rem; }
    .loading-state span { width:30%; height:.45rem; border-radius:2px; background:var(--surface-raised); }.loading-state span:nth-child(2) { width:18%; }.loading-state span:nth-child(3) { width:12%; }
    .status-chip { display:inline-flex; align-items:center; padding:.22rem .48rem; border:1px solid var(--border); border-radius:99px; color:var(--text-secondary); font-size:.68rem; line-height:1; white-space:nowrap; }.status-chip.good { color:var(--good); border-color:color-mix(in srgb,var(--good) 35%,transparent); background:var(--good-soft); }.status-chip.warning { color:var(--warning); border-color:color-mix(in srgb,var(--warning) 35%,transparent); background:color-mix(in srgb,var(--warning) 10%,transparent); }.status-chip.danger { color:var(--danger); border-color:color-mix(in srgb,var(--danger) 35%,transparent); background:var(--danger-soft); }
    .empty-state { flex-direction:column; gap:.35rem; }.empty-state h2 { margin:.4rem 0 0; font-size:.98rem; color:var(--text-primary); }.empty-state p { margin:0; }.empty-mark { color:var(--accent); font-size:1.4rem; }
  `]
})
export class ResourceTableComponent {
  @Input({ required: true }) columns: ReadonlyArray<string> = [];
  @Input({ required: true }) rows: ReadonlyArray<TableRow> = [];
  @Input() loading = true;
  @Input() error = false;

  isStatus(value: string): boolean {
    return ['New', 'Triaging', 'AwaitingApproval', 'Resolved', 'Escalated', 'Failed', 'Enabled', 'Paused', 'Active', 'Inactive'].includes(value);
  }
}
