export function formatDateTime(value: string | null | undefined): string {
  if (!value) return '-';
  const date = new Date(value);
  return Number.isNaN(date.valueOf()) ? '-' : new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

export function formatDurationMs(value: number | string | null | undefined): string {
  if (value === null || value === undefined || value === '') return '-';
  const ms = Number(value);
  if (!Number.isFinite(ms) || ms < 0) return '-';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  const seconds = ms / 1000;
  if (seconds < 60) return `${seconds.toFixed(1)} s`;
  const minutes = Math.floor(seconds / 60);
  return `${minutes}m ${Math.round(seconds % 60)}s`;
}

export function formatTokens(value: number | string | null | undefined): string {
  if (value === null || value === undefined || value === '') return '-';
  const count = Number(value);
  return Number.isFinite(count) ? count.toLocaleString() : '-';
}

export function formatCost(value: number | string | null | undefined): string {
  if (value === null || value === undefined || value === '') return '-';
  const amount = Number(value);
  return Number.isFinite(amount) ? `$${amount.toFixed(4)}` : '-';
}

export function shortId(value: string | null | undefined, length = 8): string {
  if (!value) return '-';
  return value.length <= length ? value : value.slice(0, length);
}

export function elapsedBetween(start: string | null | undefined, end: string | null | undefined): string {
  if (!start || !end) return '-';
  const startMs = Date.parse(start);
  const endMs = Date.parse(end);
  if (!Number.isFinite(startMs) || !Number.isFinite(endMs) || endMs < startMs) return '-';
  return formatDurationMs(endMs - startMs);
}
