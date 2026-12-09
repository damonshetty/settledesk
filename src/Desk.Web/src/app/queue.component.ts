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
      <section class="note demo-panel">
        <h2>What's in this demo</h2>
        <p>Synthetic data. Portfolio project. Not a real settlement system.</p>
        <ul class="demo-list">
          <li><strong>Rules and an ML.NET fail-risk model.</strong> The queue is sorted by time to cutoff. The score ranks fail risk and is not a control. <a routerLink="/">Queue</a></li>
          <li><strong>Cited drafter with a guard.</strong> A chase cites retrieved records. An uncited draft, a number that is not in the source, or an injected instruction is rejected and the template is kept. <a [routerLink]="['/trades', meta.demoTradeId]">SSI mismatch</a> · <a [routerLink]="['/trades', meta.injectionTradeId]">Injected free text</a></li>
          <li><strong>A person approves.</strong> Nothing is sent and the SSI is not changed. <a [routerLink]="['/trades', meta.demoTradeId]">Open a trade</a></li>
          <li><strong>Governance log.</strong> Who decided, which prompt, and which evidence. <a routerLink="/governance">Log</a></li>
          <li><strong>Eval scorecard.</strong> Template versus optional models on a fixed case set. A provider that was not run says so. <a routerLink="/scorecard">Scorecard</a></li>
          <li><strong>Version history.</strong> Prompt and model hashes, the eval for each version, and who promoted or rejected it. <a routerLink="/versions">Versions</a></li>
          <li><strong>Read-only MCP server.</strong> Three tools, and none of them can write. <a routerLink="/about">About</a></li>
          <li><strong>Optional hosted model with a cost cap.</strong> Azure OpenAI stays off unless environment variables are set. Past the daily cap, drafts use the template. @if (meta.drafter.usesTemplate) { This running copy uses the template. } @else { This running copy is using {{ meta.drafter.activeDrafter }}. } <a routerLink="/scorecard">Provider and cost</a></li>
        </ul>
      </section>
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
          <span>Held-out diagnosis</span>
          <strong>{{ pct(meta.diagnosis.accuracy) }}</strong>
          <small>{{ meta.diagnosis.correct }} of {{ meta.diagnosis.heldOut }} test-seed trades</small>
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
