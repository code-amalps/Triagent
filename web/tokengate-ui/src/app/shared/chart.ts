import { Component, input } from '@angular/core';
import { BaseChartDirective } from 'ng2-charts';
import type { ChartData, ChartOptions, ChartType } from 'chart.js';

/** Thin wrapper around ng2-charts so pages share sizing and theming behaviour. */
@Component({
  selector: 'app-chart',
  imports: [BaseChartDirective],
  template: `
    <div class="chart-frame" [class.tall]="tall()" [class.square]="square()">
      <canvas baseChart [type]="type()" [data]="data()" [options]="options()"></canvas>
    </div>
  `,
  styles: [
    `
      :host {
        display: block;
        width: 100%;
      }
      canvas {
        width: 100% !important;
        height: 100% !important;
      }
    `,
  ],
})
export class Chart {
  readonly type = input.required<ChartType>();
  readonly data = input.required<ChartData>();
  readonly options = input<ChartOptions>({});
  readonly tall = input(false);
  readonly square = input(false);
}
