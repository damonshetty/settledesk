import { Component, OnInit } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { cutoffLabel, DeskMeta, pct, QueueItem } from './models';

@Component({
  selector: 'app-queue',
  imports: [RouterLink],
  template: `
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    @if (meta) {
      <section class="note">
        <p>{{ meta.cycleNote }}</p>
        <p class="quiet">{{ meta.tradeCount }} fictional trades, {{ meta.tradeDateFrom }} to {{ meta.tradeDateTo }}. {{ meta.exceptionCount }} labelled exceptions. Provider {{ meta.provider }}. Prompt {{ meta.promptVersion }}. Model {{ meta.modelVersion }}.</p>
      </section>
      <section class="metrics">
        <article>
          <span>Fail-risk precision</span>
          <strong>{{ pct(meta.scorer.precision) }}</strong>
          <small>{{ meta.scorer.truePositive }} true positives, {{ meta.scorer.falsePositive }} false positives on the test split</small>
        </article>
        <article>
          <span>Fail-risk recall</span>
          <strong>{{ pct(meta.scorer.recall) }}</strong>
          <small>{{ meta.scorer.falseNegative }} test fails scored below {{ meta.decisionThreshold }}</small>
        </article>
        <article>
          <span>Diagnosis</span>
          <strong>{{ meta.diagnosis.correct }}/{{ meta.diagnosis.labelled }}</strong>
          <small>{{ meta.diagnosis.citedDrafts }} cited drafts, {{ meta.diagnosis.uncitedDrafts }} uncited</small>
        </article>
      </section>
      <p class="quiet scorer-note">{{ meta.scorerNote }}</p>
    }
    <div class="table">
      <div class="head">
        <span>Cutoff</span><span>Trade</span><span>Side</span><span>Symbol</span><span>Counterparty</span><span>Rule</span><span>Fail risk</span><span>Status</span>
      </div>
      @for (item of queue; track item.id) {
        <a class="row" [class.overdue]="item.minutesToCutoff < 0" [routerLink]="['/trades', item.id]">
          <span [class.late]="item.minutesToCutoff < 0">{{ cutoff(item.minutesToCutoff) }}</span>
          <span class="mono">{{ item.tradeRef }}</span>
          <span>{{ item.side }}</span>
          <span>{{ item.symbol }}</span>
          <span>{{ item.counterpartyName }}</span>
          <span>{{ item.ruleReasonLabel }}</span>
          <span class="num">{{ pct(item.failRisk) }}</span>
          <span class="status">{{ item.status }}</span>
        </a>
      }
    </div>
    @if (meta) {
      <p class="links">
        Open the <a [routerLink]="['/trades', meta.demoTradeId]">SSI mismatch</a>,
        the <a [routerLink]="['/trades', meta.injectionTradeId]">injected free-text</a>,
        or the <a [routerLink]="['/trades', meta.refusalTradeId]">no-evidence refusal</a>.
      </p>
    }
  `
})
export class QueueComponent implements OnInit {
  queue: QueueItem[] = [];
  meta: DeskMeta | null = null;
  error = '';
  readonly pct = pct;
  readonly cutoff = cutoffLabel;

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.meta().subscribe({
      next: (meta) => (this.meta = meta),
      error: () => (this.error = 'The workbench API is not responding.')
    });
    this.api.queue().subscribe({
      next: (queue) => (this.queue = queue),
      error: () => (this.error = 'The workbench API is not responding.')
    });
  }
}
