import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { TeamRow, TenantRow } from '../../core/api.models';
import { dateOnly, describeError } from '../../core/format';
import { SessionService } from '../../core/session.service';
import { Icon } from '../../shared/icon';

@Component({
  selector: 'app-access',
  imports: [FormsModule, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Tenants &amp; teams</h1>
          <p>Ownership boundaries for keys, budgets and usage. Keys are managed in Settings.</p>
        </div>
        <div class="toolbar">
          <span class="badge" [class]="session.canMutate() ? 'badge-success' : 'badge-neutral'">
            {{ session.canMutate() ? 'Admin · editable' : 'Viewer · read-only' }}
          </span>
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
        </div>
      </div>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      @if (notice()) {
        <div class="banner banner-warning" role="status">
          <span>{{ notice() }}</span>
          <button type="button" class="btn btn-ghost btn-sm" (click)="notice.set(null)">Dismiss</button>
        </div>
      }

      @if (session.canMutate()) {
        <section class="card" aria-labelledby="tenant-create-heading">
          <div class="card-header">
            <h2 id="tenant-create-heading">New tenant</h2>
          </div>
          <div class="card-body">
            <div class="field-row">
              <div class="field">
                <label for="t-name">Tenant name</label>
                <input
                  id="t-name"
                  class="input"
                  placeholder="Acme"
                  [ngModel]="newTenantName()"
                  (ngModelChange)="newTenantName.set($event)"
                />
              </div>
              <div class="field">
                <label for="t-team">First team (optional)</label>
                <input
                  id="t-team"
                  class="input"
                  placeholder="Platform"
                  [ngModel]="tenantTeamName()"
                  (ngModelChange)="tenantTeamName.set($event)"
                />
              </div>
              <div class="field">
                <label>&nbsp;</label>
                <button type="button" class="btn btn-primary" (click)="createTenant()" [disabled]="saving()">
                  <app-icon name="plus" />
                  Create tenant
                </button>
              </div>
            </div>
          </div>
        </section>
      }

      <section class="card" aria-labelledby="tenants-heading">
        <div class="card-header">
          <h2 id="tenants-heading">Tenants</h2>
          <span class="badge badge-neutral">{{ tenants().length }}</span>
        </div>
        @if (tenants().length === 0) {
          <div class="empty">No tenants yet.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Name</th>
                  <th scope="col" class="id-col">Tenant id</th>
                  <th scope="col" class="num">Teams</th>
                  <th scope="col" class="num">Active keys</th>
                  <th scope="col">Created</th>
                  <th scope="col"><span class="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                @for (tenant of tenants(); track tenant.id) {
                  <tr>
                    <td>
                      @if (editingTenant() === tenant.id) {
                        <input
                          class="input"
                          aria-label="Tenant name"
                          [ngModel]="editTenantName()"
                          (ngModelChange)="editTenantName.set($event)"
                        />
                      } @else {
                        {{ tenant.name }}
                      }
                    </td>
                    <td class="mono id-col">{{ tenant.id }}</td>
                    <td class="num">{{ tenant.teams }}</td>
                    <td class="num">{{ tenant.keys }}</td>
                    <td>{{ dateOnly(tenant.createdAt) }}</td>
                    <td class="num">
                      @if (session.canMutate()) {
                        @if (editingTenant() === tenant.id) {
                          <button type="button" class="btn btn-primary btn-sm" (click)="saveTenant(tenant)">Save</button>
                          <button type="button" class="btn btn-ghost btn-sm" (click)="editingTenant.set(null)">Cancel</button>
                        } @else {
                          <button type="button" class="btn btn-ghost btn-sm" (click)="startTenantEdit(tenant)">Rename</button>
                          <button type="button" class="btn btn-danger btn-sm" (click)="deleteTenant(tenant)">Delete</button>
                        }
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>

      @if (session.canMutate()) {
        <section class="card" aria-labelledby="team-create-heading">
          <div class="card-header">
            <h2 id="team-create-heading">New team</h2>
          </div>
          <div class="card-body">
            <div class="field-row">
              <div class="field">
                <label for="team-tenant">Tenant</label>
                <select
                  id="team-tenant"
                  class="select"
                  [ngModel]="newTeamTenant()"
                  (ngModelChange)="newTeamTenant.set($event)"
                >
                  @for (tenant of tenants(); track tenant.id) {
                    <option [value]="tenant.id">{{ tenant.name }}</option>
                  }
                </select>
              </div>
              <div class="field">
                <label for="team-name">Team name</label>
                <input
                  id="team-name"
                  class="input"
                  placeholder="Platform"
                  [ngModel]="teamName()"
                  (ngModelChange)="teamName.set($event)"
                />
              </div>
              <div class="field">
                <label>&nbsp;</label>
                <button type="button" class="btn btn-primary" (click)="createTeam()" [disabled]="saving()">
                  <app-icon name="plus" />
                  Create team
                </button>
              </div>
            </div>
          </div>
        </section>
      }

      <section class="card" aria-labelledby="teams-heading">
        <div class="card-header">
          <h2 id="teams-heading">Teams</h2>
          <span class="badge badge-neutral">{{ teams().length }}</span>
        </div>
        @if (teams().length === 0) {
          <div class="empty">No teams yet. Teams narrow budgets and keys inside a tenant.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Name</th>
                  <th scope="col" class="id-col">Team id</th>
                  <th scope="col">Tenant</th>
                  <th scope="col" class="num">Active keys</th>
                  <th scope="col"><span class="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                @for (team of teams(); track team.id) {
                  <tr>
                    <td>
                      @if (editingTeam() === team.id) {
                        <input
                          class="input"
                          aria-label="Team name"
                          [ngModel]="editTeamName()"
                          (ngModelChange)="editTeamName.set($event)"
                        />
                      } @else {
                        {{ team.name }}
                      }
                    </td>
                    <td class="mono id-col">{{ team.id }}</td>
                    <td>{{ tenantName(team.tenantId) }}</td>
                    <td class="num">{{ team.keys }}</td>
                    <td class="num">
                      @if (session.canMutate()) {
                        @if (editingTeam() === team.id) {
                          <button type="button" class="btn btn-primary btn-sm" (click)="saveTeam(team)">Save</button>
                          <button type="button" class="btn btn-ghost btn-sm" (click)="editingTeam.set(null)">Cancel</button>
                        } @else {
                          <button type="button" class="btn btn-ghost btn-sm" (click)="startTeamEdit(team)">Rename</button>
                          <button type="button" class="btn btn-danger btn-sm" (click)="deleteTeam(team)">Delete</button>
                        }
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>
    </div>
  `,
  styles: [
    `
      .sr-only {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
        white-space: nowrap;
      }
      td .btn {
        white-space: nowrap;
      }
      @media (max-width: 64rem) {
        .id-col {
          display: none;
        }
      }
    `,
  ],
})
export class AccessPage {
  private readonly api = inject(ApiService);
  readonly session = inject(SessionService);

  readonly tenants = signal<TenantRow[]>([]);
  readonly teams = signal<TeamRow[]>([]);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);

  readonly newTenantName = signal('');
  readonly tenantTeamName = signal('');
  readonly teamName = signal('');
  readonly newTeamTenant = signal('');

  readonly editingTenant = signal<string | null>(null);
  readonly editTenantName = signal('');
  readonly editingTeam = signal<string | null>(null);
  readonly editTeamName = signal('');

  readonly tenantLookup = computed(
    () => new Map(this.tenants().map((tenant) => [tenant.id, tenant.name])),
  );

  readonly dateOnly = dateOnly;

  constructor() {
    this.load();
  }

  tenantName(id: string): string {
    return this.tenantLookup().get(id) ?? id;
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.api.tenants().subscribe({
      next: (tenants) => {
        this.tenants.set(tenants.data);
        if (!this.newTeamTenant() && tenants.data.length > 0) {
          const own = this.session.profile()?.tenantId;
          this.newTeamTenant.set(
            tenants.data.some((tenant) => tenant.id === own) ? own! : tenants.data[0].id,
          );
        }
        this.api.teams().subscribe({
          next: (teams) => {
            this.teams.set(teams.data);
            this.loading.set(false);
          },
          error: (error) => {
            this.error.set(describeError(error));
            this.loading.set(false);
          },
        });
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  createTenant(): void {
    const name = this.newTenantName().trim();
    if (!name) {
      this.notice.set('Tenant name is required.');
      return;
    }

    this.saving.set(true);
    this.api
      .createTenant({ name, teamName: this.tenantTeamName().trim() || null })
      .subscribe({
        next: () => {
          this.newTenantName.set('');
          this.tenantTeamName.set('');
          this.saving.set(false);
          this.load();
        },
        error: (error) => {
          this.notice.set(describeError(error));
          this.saving.set(false);
        },
      });
  }

  startTenantEdit(tenant: TenantRow): void {
    this.editingTenant.set(tenant.id);
    this.editTenantName.set(tenant.name);
  }

  saveTenant(tenant: TenantRow): void {
    const name = this.editTenantName().trim();
    if (!name) {
      this.notice.set('Tenant name is required.');
      return;
    }

    this.api.updateTenant(tenant.id, name).subscribe({
      next: () => {
        this.editingTenant.set(null);
        this.load();
      },
      error: (error) => this.notice.set(describeError(error)),
    });
  }

  deleteTenant(tenant: TenantRow): void {
    if (
      !window.confirm(
        `Delete tenant “${tenant.name}”? Tenants with keys, budgets or usage cannot be deleted.`,
      )
    ) {
      return;
    }

    this.api.deleteTenant(tenant.id).subscribe({
      next: () => this.load(),
      error: (error) => this.notice.set(describeError(error)),
    });
  }

  createTeam(): void {
    const name = this.teamName().trim();
    if (!this.newTeamTenant()) {
      this.notice.set('Choose a tenant first.');
      return;
    }
    if (!name) {
      this.notice.set('Team name is required.');
      return;
    }

    this.saving.set(true);
    this.api.createTeam({ tenantId: this.newTeamTenant(), name }).subscribe({
      next: () => {
        this.teamName.set('');
        this.saving.set(false);
        this.load();
      },
      error: (error) => {
        this.notice.set(describeError(error));
        this.saving.set(false);
      },
    });
  }

  startTeamEdit(team: TeamRow): void {
    this.editingTeam.set(team.id);
    this.editTeamName.set(team.name);
  }

  saveTeam(team: TeamRow): void {
    const name = this.editTeamName().trim();
    if (!name) {
      this.notice.set('Team name is required.');
      return;
    }

    this.api.updateTeam(team.id, name).subscribe({
      next: () => {
        this.editingTeam.set(null);
        this.load();
      },
      error: (error) => this.notice.set(describeError(error)),
    });
  }

  deleteTeam(team: TeamRow): void {
    if (!window.confirm(`Delete team “${team.name}”? Teams with keys or budgets cannot be deleted.`)) {
      return;
    }

    this.api.deleteTeam(team.id).subscribe({
      next: () => this.load(),
      error: (error) => this.notice.set(describeError(error)),
    });
  }
}
