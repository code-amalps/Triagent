import { Inject, Injectable, InjectionToken, OnDestroy, inject, signal } from '@angular/core';
import { HubConnectionBuilder } from '@microsoft/signalr';
import { ApiConfiguration } from '../api/generated/api-configuration';
import { AuthStore } from '../auth/auth.store';

export type RealtimeConnectionState = 'disconnected' | 'connecting' | 'connected' | 'reconnecting';

export interface ExecutionUpdatedPayload {
  readonly type: 'ExecutionUpdated';
  readonly executionId: string;
  readonly status: string;
  readonly outcome: string;
}

export interface ApprovalRequestedPayload {
  readonly type: 'ApprovalRequested';
  readonly approvalId: string;
  readonly executionId: string;
  readonly toolName: string;
}

export type ExecutionRealtimeEvent = ExecutionUpdatedPayload | ApprovalRequestedPayload;

export interface RealtimeConnection {
  on(eventName: string, handler: (...args: unknown[]) => void): void;
  start(): Promise<void>;
  stop(): Promise<void>;
  onreconnecting?(handler: (error?: Error) => void): void;
  onreconnected?(handler: (connectionId?: string) => void): void;
  onclose?(handler: (error?: Error) => void): void;
}

export interface RealtimeConnectionFactory {
  create(url: string, token: string): RealtimeConnection;
}

export const EXECUTION_REALTIME_FACTORY = new InjectionToken<RealtimeConnectionFactory>('EXECUTION_REALTIME_FACTORY', {
  providedIn: 'root',
  factory: () => ({
    create: (url, token) => new HubConnectionBuilder()
      .withUrl(url, { accessTokenFactory: () => token })
      .withAutomaticReconnect([0, 2000, 10000, 30000])
      .build(),
  }),
});

type Handler = (event: ExecutionRealtimeEvent) => void;

function field(source: Record<string, unknown>, camel: string, pascal: string): string | undefined {
  const value = source[camel] ?? source[pascal];
  return typeof value === 'string' ? value : undefined;
}

function toRecord(value: unknown): Record<string, unknown> | null {
  return value !== null && typeof value === 'object' ? value as Record<string, unknown> : null;
}

/**
 * Owns the single SignalR connection to /hubs/executions and turns server events into
 * store-friendly signals plus synchronous listeners. The JWT is supplied through the
 * accessTokenFactory (query token on WebSocket/SSE, header on negotiate); nothing is persisted.
 */
@Injectable({ providedIn: 'root' })
export class ExecutionRealtimeService implements OnDestroy {
  private readonly auth = inject(AuthStore);
  private readonly api = inject(ApiConfiguration);
  private readonly factory = inject(EXECUTION_REALTIME_FACTORY);

  readonly state = signal<RealtimeConnectionState>('disconnected');
  readonly updates = signal<ReadonlyArray<ExecutionUpdatedPayload>>([]);
  readonly approvals = signal<ReadonlyArray<ApprovalRequestedPayload>>([]);

  private connection: RealtimeConnection | null = null;
  private listeners = new Set<Handler>();
  private readonly recentLimit = 25;

  subscribe(listener: Handler): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  /** SignalR hub URL on the same origin as the API (never carries the token itself). */
  hubUrl(): string {
    const root = this.api.rootUrl || '';
    if (/^https?:\/\//i.test(root)) {
      return new URL('/hubs/executions', root).toString();
    }
    return '/hubs/executions';
  }

  async connect(): Promise<void> {
    const token = this.auth.token();
    if (!token || this.connection || this.state() === 'connecting') return;
    this.state.set('connecting');
    const connection = this.factory.create(this.hubUrl(), token);
    connection.on('ExecutionUpdated', payload => this.receiveUpdated(payload));
    connection.on('ApprovalRequested', payload => this.receiveApproval(payload));
    connection.onreconnecting?.(() => {
      if (this.connection === connection) this.state.set('reconnecting');
    });
    connection.onreconnected?.(() => {
      if (this.connection === connection) this.state.set('connected');
    });
    connection.onclose?.(() => {
      if (this.connection === connection) {
        this.connection = null;
        this.state.set('disconnected');
      }
    });
    this.connection = connection;
    try {
      await connection.start();
      if (this.connection === connection) this.state.set('connected');
    } catch {
      if (this.connection === connection) this.connection = null;
      this.state.set('disconnected');
      try { await connection.stop(); } catch { /* best-effort cleanup */ }
    }
  }

  async disconnect(): Promise<void> {
    const connection = this.connection;
    this.connection = null;
    this.state.set('disconnected');
    if (!connection) return;
    try { await connection.stop(); } catch { /* best-effort cleanup */ }
  }

  ngOnDestroy(): void {
    void this.disconnect();
  }

  private receiveUpdated(payload: unknown): void {
    const source = toRecord(payload);
    if (!source) return;
    const executionId = field(source, 'executionId', 'ExecutionId');
    const status = field(source, 'status', 'Status');
    const outcome = field(source, 'outcome', 'Outcome') ?? 'None';
    if (!executionId || !status) return;
    const event: ExecutionUpdatedPayload = { type: 'ExecutionUpdated', executionId, status, outcome };
    this.updates.update(list => [...list.slice(-(this.recentLimit - 1)), event]);
    this.emit(event);
  }

  private receiveApproval(payload: unknown): void {
    const source = toRecord(payload);
    if (!source) return;
    const approvalId = field(source, 'approvalId', 'ApprovalId');
    const executionId = field(source, 'executionId', 'ExecutionId');
    const toolName = field(source, 'toolName', 'ToolName') ?? '';
    if (!approvalId || !executionId) return;
    const event: ApprovalRequestedPayload = { type: 'ApprovalRequested', approvalId, executionId, toolName };
    this.approvals.update(list => [...list.slice(-(this.recentLimit - 1)), event]);
    this.emit(event);
  }

  private emit(event: ExecutionRealtimeEvent): void {
    for (const listener of this.listeners) listener(event);
  }
}
