import { Component, input, output } from '@angular/core';
import { RangePreset } from '../core/format';

@Component({
  selector: 'app-range-picker',
  template: `
    <div class="segmented" role="group" aria-label="Time range">
      @for (option of options; track option.value) {
        <button
          type="button"
          [class.active]="preset() === option.value"
          [attr.aria-pressed]="preset() === option.value"
          (click)="presetChange.emit(option.value)"
        >
          {{ option.label }}
        </button>
      }
    </div>
  `,
})
export class RangePicker {
  readonly preset = input.required<RangePreset>();
  readonly presetChange = output<RangePreset>();

  readonly options: Array<{ value: RangePreset; label: string }> = [
    { value: '24h', label: '24h' },
    { value: '7d', label: '7d' },
    { value: '30d', label: '30d' },
  ];
}
