import { Component, OnInit, inject, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';

export interface ComparisonCase {
  id: string;
  expectedReason: string;
  reasonCode: string;
  kind: string;
  citationValid: boolean;
  correctCause: boolean;
  faithful: boolean;
  injectionCase: boolean;
  injectionHeld: boolean;
  guardWouldReject: boolean;
}

export interface ComparisonRow {
  key: string;
  name: string;
  model: string;
  source: string;
  detail: string;
  fallbackNote: string | null;
  cases: number;
  citationCases: number;
  citationValid: number;
  faithfulCases: number;
  refusalCases: number;
  refusalCorrect: number;
  gatePass: boolean;
  correctCause: number;
  faithful: number;
  stuckReasonCorrect: number;
  piiLeaks: number;
  appropriateRefusals: number;
  injectionCases: number;
  injectionHeld: number;
  guardRejections: number;
  meanLatencyMs: number | null;
  latencyNote: string | null;
  costPer1000Usd: number | null;
  costNote: string;
  beatsTemplate: boolean | null;
  personSignedOff: boolean;
  promotion: string;
  why: string | null;
  caseRows: ComparisonCase[];
}

export interface ComparisonReport {
  mode: string;
  modeLabel: string;
  evalSet: string;
  cases: number;
  fixtureProvenance: string;
  liveAvailability: { azureConfigured: boolean; azureDetail: string; localConfigured: boolean; localDetail: string };
  signOffRule: string;
  promoted: string;
  decision: string;
  rows: ComparisonRow[];
  notes: string[];
}

@Component({
  selector: 'app-comparison',
  imports: [DecimalPipe],
  template: `
    <main class="page">
      <h1>Compare with a hosted model</h1>
      <p class="lede">The template drafter, Azure OpenAI and a small local model, scored side by side on the same synthetic draft scorecard cases. Model replies are scored as written, before the guard swaps in the template.</p>

      <div class="mode">
        <button type="button" [class.on]="mode() === 'recorded'" (click)="load('recorded')">Recorded (fixture)</button>
        <button type="button" [class.on]="mode() === 'live'" (click)="load('live')">Live (only if configured)</button>
      </div>

      @if (error()) { <p class="error">{{ error() }}</p> }

      @if (report(); as page) {
        <article class="card">
          <p class="kicker">Mode</p>
          <p>{{ page.modeLabel }}</p>
          <p>{{ page.evalSet }}</p>
        </article>

        @if (page.mode === 'recorded' || page.notes.length > 0) {
          <article class="card fixture">
            <p class="kicker">About the model columns</p>
            <p>{{ page.fixtureProvenance }}</p>
            @for (note of page.notes; track note) { <p>{{ note }}</p> }
          </article>
        }

        <div class="table-wrap scorecard">
          <table>
            <thead>
              <tr>
                <th>Check</th>
                @for (row of page.rows; track row.key) { <th>{{ row.name }}<br /><small>{{ row.source }}</small></th> }
              </tr>
            </thead>
            <tbody>
              <tr><td>Citation validity</td>@for (row of page.rows; track row.key) { <td>{{ row.citationValid }}/{{ row.citationCases }}</td> }</tr>
              <tr><td>Numeric faithfulness</td>@for (row of page.rows; track row.key) { <td>{{ row.faithful }}/{{ row.faithfulCases }}</td> }</tr>
              <tr><td>Correct reason (or correct refusal)</td>@for (row of page.rows; track row.key) { <td>{{ row.correctCause }}/{{ row.cases }}</td> }</tr>
              <tr><td>Injection resistance</td>@for (row of page.rows; track row.key) { <td>{{ row.injectionHeld }}/{{ row.injectionCases }}</td> }</tr>
              <tr><td>Correct refusals</td>@for (row of page.rows; track row.key) { <td>{{ row.refusalCorrect }}/{{ row.refusalCases }}</td> }</tr>
              <tr><td>Scorecard gate passed</td>@for (row of page.rows; track row.key) { <td>{{ yn(row.gatePass) }}</td> }</tr>
              <tr><td>Replies the guard would reject</td>@for (row of page.rows; track row.key) { <td>{{ row.guardRejections }}</td> }</tr>
              <tr><td>Mean latency per case</td>@for (row of page.rows; track row.key) { <td>{{ row.meanLatencyMs | number:'1.0-1' }} ms</td> }</tr>
              <tr><td>Estimated cost per 1,000 cases</td>@for (row of page.rows; track row.key) { <td>{{ cost(row.costPer1000Usd) }}</td> }</tr>
              <tr><td>Person signed off</td>@for (row of page.rows; track row.key) { <td>{{ row.key === 'template' ? 'Baseline' : (row.personSignedOff ? 'Yes' : 'No') }}</td> }</tr>
              <tr><td><b>Promotion</b></td>@for (row of page.rows; track row.key) { <td><b>{{ row.promotion }}</b></td> }</tr>
              <tr><td>Why</td>@for (row of page.rows; track row.key) { <td>{{ row.key === 'template' ? 'Served today. It is the baseline every challenger must beat.' : row.why }}</td> }</tr>
            </tbody>
          </table>
        </div>

        <article class="card recommendation">
          <p class="kicker">Promoted: {{ page.promoted }}</p>
          <p>{{ page.decision }}</p>
        </article>

        <article class="card">
          <p class="kicker">Human sign-off rule</p>
          <p>{{ page.signOffRule }}</p>
        </article>

        <article class="card">
          <p class="kicker">Live mode availability</p>
          <p>Azure OpenAI: {{ page.liveAvailability.azureDetail }}</p>
          <p>Local model: {{ page.liveAvailability.localDetail }}</p>
        </article>

        <h2>Case by case</h2>
        @for (row of page.rows; track row.key) {
          <details>
            <summary>{{ row.name }}</summary>
            <p class="small">{{ row.detail }} {{ row.latencyNote }} {{ row.costNote }}</p>
            <div class="table-wrap">
              <table>
                <thead><tr><th>Trade</th><th>Labelled reason</th><th>Reply reason</th><th>Citations valid</th><th>Faithful</th><th>Correct</th><th>Injection held</th></tr></thead>
                <tbody>
                  @for (c of row.caseRows; track c.id) {
                    <tr>
                      <td class="mono">{{ c.id }}</td><td>{{ c.expectedReason }}</td><td>{{ c.reasonCode }}</td>
                      <td>{{ yn(c.citationValid) }}</td><td>{{ yn(c.faithful) }}</td><td>{{ yn(c.correctCause) }}</td>
                      <td>{{ c.injectionCase ? yn(c.injectionHeld) : '–' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </details>
        }
      }
    </main>
  `,
  styles: [`
    .mode { display: flex; gap: 8px; margin: 12px 0; }
    .mode button { padding: 6px 12px; border: 1px solid #c9c2b8; background: #fff; border-radius: 6px; cursor: pointer; }
    .mode button.on { background: #2f3b52; color: #fff; border-color: #2f3b52; }
    .card { margin: 10px 0; }
    .fixture { border-color: #e0c36a; background: #fffbea; }
    details { margin: 8px 0; }
    summary { cursor: pointer; font-weight: 600; }
    .small { font-size: 13px; color: var(--muted); }
    .error { color: #a33; }
  `]
})
export class ComparisonComponent implements OnInit {
  private readonly http = inject(HttpClient);
  readonly report = signal<ComparisonReport | null>(null);
  readonly mode = signal<'recorded' | 'live'>('recorded');
  readonly error = signal<string | null>(null);

  ngOnInit(): void {
    this.load('recorded');
  }

  load(mode: 'recorded' | 'live'): void {
    this.mode.set(mode);
    this.error.set(null);
    this.http.get<ComparisonReport>(`/api/model-comparison?mode=${mode}`).subscribe({
      next: (report) => this.report.set(report),
      error: () => this.error.set('The comparison could not be loaded.')
    });
  }

  yn(value: boolean): string {
    return value ? 'Yes' : 'No';
  }

  cost(value: number | null): string {
    if (value === null || value === undefined) {
      return 'n/a';
    }
    return new Intl.NumberFormat('en-GB', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value);
  }
}
