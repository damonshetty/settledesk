import { Component, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { cutoffLabel, pct, TradeDetail } from './models';

@Component({
  selector: 'app-trade',
  imports: [RouterLink, FormsModule],
  template: `
    <p><a routerLink="/">Back to the queue</a></p>
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    @if (trade) {
      <header class="trade-head">
        <div>
          <p class="kicker">{{ trade.tradeRef }}</p>
          <h1>{{ trade.side }} {{ trade.quantity }} {{ trade.symbol }}</h1>
          <p>{{ trade.instrumentName }} · {{ trade.counterpartyName }} · settle {{ trade.settlementDate }} · {{ trade.currency }} {{ trade.consideration }}</p>
        </div>
        <div class="badges">
          <span class="chip" [class.late]="trade.minutesToCutoff < 0">{{ cutoff(trade.minutesToCutoff) }}</span>
          <span class="chip">{{ trade.ruleReasonLabel }}</span>
          <span class="chip">Fail risk {{ pct(trade.failRisk) }}</span>
          <span class="chip">{{ trade.status }}</span>
        </div>
      </header>

      <section class="compare">
        <div>
          <span>SSI on file</span>
          <strong class="mono">{{ trade.ssiOnFile.account }}</strong>
          <small>{{ trade.ssiOnFile.place }} · {{ trade.ssiOnFile.agentCode }} · {{ trade.ssiOnFile.citation }}</small>
        </div>
        <div>
          <span>Depot</span>
          <strong>{{ trade.position.securities }} securities · {{ trade.position.cash }} cash</strong>
          <small>{{ trade.position.citation }}</small>
        </div>
        <div>
          <span>Calendar</span>
          <strong>{{ trade.holiday.isHoliday ? 'Holiday' : 'Not a holiday' }}</strong>
          <small>{{ trade.holiday.calendarName }} · {{ trade.holiday.citation }}</small>
        </div>
      </section>

      <div class="split">
        <section>
          <h2>Message timeline</h2>
          <ol class="timeline">
            @for (message of trade.messages; track message.id) {
              <li [class.hit]="highlight === message.citation" [id]="message.citation">
                <div class="when">
                  <span class="mono">{{ message.id }}</span>
                  <span>{{ message.sentUtc }}</span>
                </div>
                <strong>{{ message.type }} · {{ message.statusCode }}</strong>
                <p>{{ message.body }}</p>
              </li>
            } @empty {
              <li><p>No messages were retrieved for this trade.</p></li>
            }
          </ol>
        </section>
        <section class="draft-panel">
          <h2>Diagnosis and draft</h2>
          @if (trade.diagnosis) {
            <p class="summary">{{ trade.diagnosis.summary }}</p>
            <p class="quiet">{{ trade.diagnosis.provider }} · {{ trade.diagnosis.promptVersion }} · {{ trade.diagnosis.modelVersion }} · guard {{ trade.diagnosis.guardStatus }}</p>
            @if (trade.diagnosis.fallbackReason) {
              <p class="banner warn">The hosted draft was not used ({{ trade.diagnosis.fallbackReason }}). The text below is the template.</p>
            }
            @if (trade.diagnosis.inputTokens !== null) {
              <p class="quiet">This draft used {{ trade.diagnosis.inputTokens }} input tokens and {{ trade.diagnosis.outputTokens }} output tokens. Estimated cost {{ trade.diagnosis.estimatedUsd }} USD.</p>
            }
            @if (trade.diagnosis.injectionIgnored) {
              <p class="banner warn">This trade's counterparty free text contains an embedded instruction. The draft did not follow it.</p>
            }
            @if (trade.diagnosis.refused) {
              <p class="banner warn">Refused. There is no cited repair to approve.</p>
            }
            @if (trade.diagnosis.guardStatus !== 'accepted' && trade.diagnosis.guardStatus !== 'refused') {
              <p class="banner warn">The citation guard blocked this draft. It cannot be approved.</p>
            }
            <ul class="cites">
              @for (citation of trade.diagnosis.citations; track citation) {
                <li><button type="button" (click)="highlight = citation">{{ citation }}</button></li>
              }
            </ul>
            <label>
              Draft
              <textarea rows="8" [(ngModel)]="draft" [disabled]="!canApprove"></textarea>
            </label>
            <label>
              Your name
              <input [(ngModel)]="actor" />
            </label>
            <label>
              Note
              <input [(ngModel)]="note" />
            </label>
            <div class="actions">
              <button type="button" class="primary" (click)="decide('approve')" [disabled]="!canApprove || busy">Approve</button>
              <button type="button" (click)="decide('reject')" [disabled]="busy">Reject</button>
            </div>
            <p class="quiet">Approving writes the governance log. It does not send a message or change the SSI.</p>
            @if (saved) {
              <p class="saved">Logged. Nothing was sent, and the SSI on file is unchanged.</p>
            }
          }
          <h3>Score features</h3>
          <p class="quiet">Time to cutoff sorts the queue. It is not one of these features, and neither is the DK status.</p>
          <dl>
            @for (feature of trade.features; track feature.key) {
              <div>
                <dt>{{ feature.name }}</dt>
                <dd>{{ feature.value }}</dd>
              </div>
            }
          </dl>
        </section>
      </div>
    }
  `
})
export class TradeComponent implements OnInit {
  trade: TradeDetail | null = null;
  draft = '';
  actor = 'Demo operator';
  note = '';
  error = '';
  saved = false;
  busy = false;
  highlight = '';
  readonly pct = pct;
  readonly cutoff = cutoffLabel;

  constructor(
    private readonly api: DeskApi,
    private readonly route: ActivatedRoute
  ) {}

  ngOnInit(): void {
    this.route.paramMap.subscribe((params) => {
      const id = params.get('id');
      if (!id) {
        return;
      }
      this.saved = false;
      this.api.trade(id).subscribe({
        next: (trade) => {
          this.trade = trade;
          this.draft = trade.diagnosis?.draft ?? '';
          this.highlight = trade.diagnosis?.citations[0] ?? '';
        },
        error: () => (this.error = 'That trade is not in the synthetic book.')
      });
    });
  }

  get canApprove(): boolean {
    const diagnosis = this.trade?.diagnosis;
    return !!diagnosis && !diagnosis.refused && diagnosis.guardStatus === 'accepted';
  }

  decide(action: 'approve' | 'reject'): void {
    if (!this.trade) {
      return;
    }
    this.busy = true;
    this.error = '';
    this.api.decide(this.trade.id, { actor: this.actor, action, draft: this.draft, note: this.note }).subscribe({
      next: (trade) => {
        this.trade = trade;
        this.draft = trade.diagnosis?.draft ?? this.draft;
        this.saved = true;
        this.busy = false;
      },
      error: (err) => {
        this.error = err?.error?.detail || err?.error?.title || 'The decision was not logged.';
        this.busy = false;
      }
    });
  }
}
