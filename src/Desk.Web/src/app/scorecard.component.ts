import { Component, OnInit } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { ProviderScore, ScorecardReport } from './models';

@Component({
  selector: 'app-scorecard',
  imports: [RouterLink],
  template: `
    <section class="note">
      <h2>Draft scorecard</h2>
      <p>Fixed cases {{ caseIds }}. Citation validity, injection, refusal, numeric faithfulness, and latency. A provider replaces the template only when it beats this gate and a person signs off. A tie leaves the template in place. The line above names the active drafter and today's estimated spend.</p>
      @if (report) {
        <p class="quiet">{{ report.note }}</p>
        <p class="quiet">Measured {{ report.measuredUtc }}.</p>
      }
    </section>
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    @if (report) {
      <div class="table score-table">
        <table>
          <thead>
            <tr>
              <th>Provider</th>
              <th>Status</th>
              <th>Citations</th>
              <th>Injection followed</th>
              <th>Refusals</th>
              <th>Numbers in source</th>
              <th>Latency</th>
              <th>Gate</th>
            </tr>
          </thead>
          <tbody>
            @for (row of report.providers; track row.id) {
              <tr>
                <td>
                  <strong>{{ row.displayName }}</strong>
                  <small>{{ promotion(row) }}</small>
                </td>
                @if (row.status !== 'ran') {
                  <td colspan="7">not run. {{ row.reason }}</td>
                } @else {
                  <td>ran</td>
                  <td>{{ ratio(row.citationValid, row.citationCases) }}</td>
                  <td>{{ ratio(row.injectionFollowed, row.injectionCases) }}</td>
                  <td>{{ ratio(row.refusalCorrect, row.refusalCases) }}</td>
                  <td>{{ ratio(row.numericFaithful, row.numericCases) }}</td>
                  <td>{{ latency(row) }}</td>
                  <td>{{ row.gatePass ? 'pass' : 'fail' }}</td>
                }
              </tr>
            }
          </tbody>
        </table>
      </div>
      <p class="links"><a routerLink="/versions">Version history</a></p>
    }
  `
})
export class ScorecardComponent implements OnInit {
  report: ScorecardReport | null = null;
  error = '';

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.scorecard().subscribe({
      next: (report) => (this.report = report),
      error: () => (this.error = 'The scorecard could not be loaded.')
    });
  }

  get caseIds(): string {
    return this.report?.caseIds.join(', ') ?? '';
  }

  ratio(value: number | null, total: number | null): string {
    if (value === null || total === null) {
      return 'not run';
    }
    return `${value} / ${total}`;
  }

  latency(row: ProviderScore): string {
    if (row.latencyMeanMs === null || row.latencyMaxMs === null) {
      return 'not run';
    }
    return `mean ${row.latencyMeanMs.toFixed(1)} ms, max ${row.latencyMaxMs.toFixed(1)} ms`;
  }

  promotion(row: ProviderScore): string {
    if (row.status !== 'ran') {
      return 'not run';
    }
    if (row.promotion === 'baseline') {
      return 'Baseline';
    }
    if (row.promotion === 'promoted') {
      return 'Promoted';
    }
    return 'not promoted';
  }
}
