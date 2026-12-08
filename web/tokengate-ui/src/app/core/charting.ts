import type { ChartOptions } from 'chart.js';

export interface ChartPalette {
  text: string;
  muted: string;
  grid: string;
  surface: string;
  accent: string;
  success: string;
  info: string;
  warning: string;
  danger: string;
  series: string[];
}

function css(name: string, fallback: string): string {
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return value || fallback;
}

export function chartPalette(): ChartPalette {
  const accent = css('--accent-600', '#4f5bd5');
  const success = css('--success-600', '#1f9d55');
  const info = css('--info-600', '#0e7490');
  const warning = css('--warning-600', '#b45309');
  const danger = css('--danger-600', '#dc2626');

  return {
    text: css('--text-primary', '#111827'),
    muted: css('--text-secondary', '#4b5563'),
    grid: css('--border-subtle', '#e5e7eb'),
    surface: css('--bg-surface', '#ffffff'),
    accent,
    success,
    info,
    warning,
    danger,
    series: [accent, success, info, warning, danger, '#8b5cf6', '#ec4899', '#14b8a6'],
  };
}

export function baseChartOptions(chart: 'line' | 'bar' | 'doughnut' = 'line'): ChartOptions {
  const palette = chartPalette();
  const isDoughnut = chart === 'doughnut';

  return {
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    interaction: { mode: 'index', intersect: false },
    plugins: {
      legend: {
        display: true,
        position: 'bottom',
        align: 'start',
        labels: {
          color: palette.muted,
          boxWidth: 10,
          boxHeight: 10,
          usePointStyle: true,
          pointStyle: 'circle',
          padding: 14,
          font: { size: 11 },
        },
      },
      tooltip: {
        backgroundColor: palette.surface,
        titleColor: palette.text,
        bodyColor: palette.muted,
        borderColor: palette.grid,
        borderWidth: 1,
        padding: 10,
        boxPadding: 4,
      },
    },
    scales: isDoughnut
      ? undefined
      : {
          x: {
            grid: { display: false },
            border: { color: palette.grid },
            ticks: { color: palette.muted, maxRotation: 0, autoSkipPadding: 16, font: { size: 11 } },
          },
          y: {
            beginAtZero: true,
            grid: { color: palette.grid },
            border: { display: false },
            ticks: { color: palette.muted, font: { size: 11 } },
          },
        },
  };
}
