import { RealtimeConnection, RealtimeConnectionFactory } from './execution-realtime.service';

export class FakeRealtimeConnection implements RealtimeConnection {
  readonly handlers = new Map<string, (...args: unknown[]) => void>();
  started = false;
  stopped = false;
  startError: Error | null = null;
  private reconnectHandler?: (connectionId?: string) => void;
  private reconnectingHandler?: (error?: Error) => void;
  private closeHandler?: (error?: Error) => void;

  on(eventName: string, handler: (...args: unknown[]) => void): void {
    this.handlers.set(eventName, handler);
  }

  async start(): Promise<void> {
    if (this.startError) throw this.startError;
    this.started = true;
  }

  async stop(): Promise<void> {
    this.stopped = true;
  }

  onreconnecting(handler: (error?: Error) => void): void { this.reconnectingHandler = handler; }
  onreconnected(handler: (connectionId?: string) => void): void { this.reconnectHandler = handler; }
  onclose(handler: (error?: Error) => void): void { this.closeHandler = handler; }

  emit(eventName: string, payload?: unknown): void {
    this.handlers.get(eventName)?.(payload);
  }

  simulateReconnecting(): void { this.reconnectingHandler?.(new Error('lost')); }
  simulateReconnected(): void { this.reconnectHandler?.('connection-2'); }
  simulateClosed(): void { this.closeHandler?.(); }
}

export class FakeRealtimeFactory implements RealtimeConnectionFactory {
  readonly created: Array<{ url: string; token: string; connection: FakeRealtimeConnection }> = [];
  readonly connection = new FakeRealtimeConnection();

  create(url: string, token: string): RealtimeConnection {
    this.created.push({ url, token, connection: this.connection });
    return this.connection;
  }
}
