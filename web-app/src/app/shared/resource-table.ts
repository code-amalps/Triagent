import { Component, EventEmitter, Input, Output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { StatusChipComponent } from './status-chip';

export interface TableRow {
  readonly key: string;
  readonly cells: ReadonlyArray<string>;
  readonly link?: string;
  readonly action?: { readonly label: string; readonly disabled?: boolean };
}

@Component({
  selector: 'app-resource-table',
  imports: [RouterLink, StatusChipComponent],
  template: `
    <div class="table-wrap">
      @if (loading) {
        <div class="loading-state" role="status" aria-busy="true"><span></span><span></span><span></span>Loading records</div>
      } @else if (error) {
        <div class="empty-state" role="alert"><span class="empty-mark" aria-hidden="true">!</span><h2>Records could not be loaded</h2><p>Check your connection and try again.</p></div>
      } @else if (rows.length === 0) {
        <div class="empty-state" role="status"><span class="empty-mark" aria-hidden="true">-</span><h2>No records yet</h2><p>New records for this workspace will appear here.</p></div>
      } @else {
        <table>
          <thead><tr>@for (column of columns; track column) { <th scope="col">{{ column }}</th> }@if (hasActions()) { <th scope="col">Action</th> }</tr></thead>
          <tbody>@for (row of rows; track row.key) {
            <tr>
              @for (cell of row.cells; track $index) {
                <td>
                  @if ($index === 0 && row.link) { <a class="row-link" [routerLink]="row.link">{{ cell }}</a> }
                  @else if (isStatus(cell)) { <app-status-chip [status]="cell" /> }
                  @else { {{ cell }} }
                </td>
              }
              @if (hasActions()) {
                <td>@if (row.action) { <button class="row-action" type="button" [disabled]="row.action.disabled" (click)="action.emit(row.key)">{{ row.action.label }}</button> }</td>
              }
            </tr>
          }</tbody>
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
    .row-link { color:inherit; text-decoration:none; }.row-link:hover { color:var(--accent); text-decoration:underline; }
    .row-action { min-height:1.85rem; padding:0 .6rem; border:1px solid var(--border); border-radius:.4rem; color:var(--text-primary); background:var(--surface-raised); font-size:.72rem; font-weight:600; cursor:pointer; white-space:nowrap; }
    .row-action:hover:not(:disabled) { border-color:var(--accent); }.row-action:disabled { opacity:.55; cursor:not-allowed; }
    .loading-state,.empty-state { min-height:13rem; display:flex; align-items:center; justify-content:center; gap:.6rem; color:var(--text-muted); font-size:.82rem; }
    .loading-state span { width:30%; height:.45rem; border-radius:2px; background:var(--surface-raised); }.loading-state span:nth-child(2) { width:18%; }.loading-state span:nth-child(3) { width:12%; }
    .empty-state { flex-direction:column; gap:.35rem; }.empty-state h2 { margin:.4rem 0 0; font-size:.98rem; color:var(--text-primary); }.empty-state p { margin:0; }.empty-mark { color:var(--accent); font-size:1.4rem; }
  `]
})
export class ResourceTableComponent {
  @Input({ required: true }) columns: ReadonlyArray<string> = [];
  @Input({ required: true }) rows: ReadonlyArray<TableRow> = [];
  @Input() loading = true;
  @Input() error = false;
  @Output() action = new EventEmitter<string>();

  isStatus(value: string): boolean {
    return ['New', 'Triaging', 'AwaitingApproval', 'Resolved', 'Escalated', 'Failed', 'Enabled', 'Paused', 'Active', 'Inactive', 'Succeeded', 'Abstained', 'Cancelled', 'Running', 'Queued'].includes(value);
  }

  hasActions(): boolean {
    return this.rows.some(row => row.action !== undefined);
  }
}
