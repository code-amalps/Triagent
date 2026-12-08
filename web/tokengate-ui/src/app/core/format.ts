export const moneyFormatter = new Intl.NumberFormat('en-US', {
  style: 'currency',
  currency: 'USD',
  minimumFractionDigits: 2,
  maximumFractionDigits: 4,
});

export const compactMoneyFormatter = new Intl.NumberFormat('en-US', {
  style: 'currency',
  currency: 'USD',
  notation: 'compact',
  maximumFractionDigits: 2,
});

export function money(value: number | null | undefined): string {
  return moneyFormatter.format(Number(value ?? 0));
}

export function compactMoney(value: number | null | undefined): string {
  return compactMoneyFormatter.format(Number(value ?? 0));
}

export function integer(value: number | null | undefined): string {
  return new Intl.NumberFormat('en-US').format(Math.round(Number(value ?? 0)));
}

export function compact(value: number | null | undefined): string {
  return new Intl.NumberFormat('en-US', {
    notation: 'compact',
    maximumFractionDigits: 1,
  }).format(Number(value ?? 0));
}

export function percent(value: number | null | undefined, digits = 1): string {
  const numeric = Number(value ?? 0);
  return `${(numeric * 100).toFixed(digits)}%`;
}

export function percentPoints(value: number | null | undefined, digits = 1): string {
  return `${Number(value ?? 0).toFixed(digits)}%`;
}

export function bytes(value: number | null | undefined): string {
  const size = Number(value ?? 0);
  if (size < 1024) {
    return `${size} B`;
  }
  if (size < 1024 * 1024) {
    return `${(size / 1024).toFixed(1)} KB`;
  }
  return `${(size / (1024 * 1024)).toFixed(1)} MB`;
}

export function dateTime(value: string | null | undefined): string {
  if (!value) {
    return '—';
  }
  return new Date(value).toLocaleString(undefined, {
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  });
}

export function dateOnly(value: string | null | undefined): string {
  if (!value) {
    return '—';
  }
  return new Date(value).toLocaleDateString(undefined, {
    month: 'short',
    day: '2-digit',
    year: 'numeric',
  });
}

export function timeLabel(value: string): string {
  const date = new Date(value);
  return date.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
}

export function dayLabel(value: string): string {
  const date = new Date(value);
  return date.toLocaleDateString(undefined, { month: 'short', day: '2-digit' });
}

export function duration(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) {
    return '—';
  }
  if (ms < 1000) {
    return `${Math.round(ms)} ms`;
  }
  return `${(ms / 1000).toFixed(2)} s`;
}

export type RangePreset = '24h' | '7d' | '30d';

export function rangeForPreset(preset: RangePreset, now = new Date()): { from: Date; to: Date } {
  const to = new Date(now);
  const from = new Date(now);
  switch (preset) {
    case '24h':
      from.setHours(from.getHours() - 24);
      break;
    case '7d':
      from.setDate(from.getDate() - 7);
      break;
    case '30d':
      from.setDate(from.getDate() - 30);
      break;
  }
  return { from, to };
}

export function bucketForPreset(preset: RangePreset): 'hour' | 'day' {
  return preset === '24h' ? 'hour' : 'day';
}

export function cacheStatusClass(status: string): string {
  if (status.startsWith('HIT')) {
    return 'badge-success';
  }
  if (status === 'BYPASS') {
    return 'badge-neutral';
  }
  return 'badge-info';
}

export function describeError(error: unknown): string {
  const httpError = error as {
    status?: number;
    message?: string;
    error?: { error?: string; message?: string; title?: string };
  };

  if (httpError?.status === 401 || httpError?.status === 403) {
    return 'Not authorized. Open “Admin key” and set a valid admin key.';
  }

  if (httpError?.status === 0) {
    return 'Cannot reach the gateway API. Start the API on port 8080 or check the dev proxy.';
  }

  const payload = httpError?.error;
  if (payload && typeof payload === 'object') {
    const message = payload.error ?? payload.message ?? payload.title;
    if (typeof message === 'string' && message.length > 0) {
      return message;
    }
  }

  return httpError?.message || 'The request failed.';
}

