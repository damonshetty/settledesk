import { Component, OnInit } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { pct, VersionPage } from './models';

@Component({
  selector: 'app-versions',
  imports: [RouterLink],
  template: `
    <section class="note">
      <h2>Versions</h2>
      @if (page) {
        <p>{{ page.note }}</p>
      }
      <p class="quiet">Times on the decisions are the frozen demo clock.</p>
    </section>
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    @if (page) {
      <h2>Prompts</h2>
      <div class="log">
        @for (prompt of page.prompts; track prompt.id) {
          <article>
            <header>
              <strong class="mono">{{ prompt.id }}</strong>
              <span class="chip">{{ prompt.promotion }}</span>
              <span class="chip">gate {{ prompt.gate }}</span>
              <span class="chip">eval {{ prompt.evalStatus }}</span>
            </header>
            <p>{{ prompt.role }}</p>
            <p class="mono wrap">SHA-256 {{ prompt.sha256 }}</p>
            @if (prompt.evalStatus === 'ran') {
              <p>
                Citations {{ share(prompt.citationValidity) }}.
                Injection followed {{ count(prompt.injectionFollowed) }}.
                Refusals correct {{ count(prompt.refusalCorrect) }} of {{ count(prompt.refusalCases) }}.
                Numbers in source {{ share(prompt.numericFaithfulness) }}.
                Mean latency {{ ms(prompt.latencyMeanMs) }}.
              </p>
            } @else {
              <p>not run</p>
            }
          </article>
        }
      </div>
      <h2>Fail-risk model</h2>
      <div class="log">
        @for (model of page.models; track model.id) {
          <article>
            <header>
              <strong class="mono">{{ model.id }}</strong>
              <span class="chip">{{ model.algorithm }}</span>
            </header>
            <p class="mono wrap">SHA-256 {{ model.sha256 }}</p>
            <p>
              Precision {{ share(model.precision) }}, recall {{ share(model.recall) }}, F1 {{ share(model.f1) }}.
              Threshold {{ model.threshold }}.
              {{ model.truePositive }} true positives, {{ model.falsePositive }} false positives,
              {{ model.trueNegative }} true negatives, {{ model.falseNegative }} false negatives.
            </p>
            <p class="quiet">{{ model.note }}</p>
          </article>
        }
      </div>
      <h2>Promotion decisions</h2>
      <div class="log">
        @for (row of page.decisions; track row.id) {
          <article>
            <header>
              <span class="mono">#{{ row.id }}</span>
              <strong>{{ row.action }}</strong>
              <span>{{ row.actor }}</span>
              <span class="quiet">{{ row.atUtc }}</span>
            </header>
            <p class="quiet">{{ row.provider }} · {{ row.promptVersion }} · {{ row.modelVersion }}</p>
            <p class="wrap">{{ row.detailJson }}</p>
          </article>
        }
      </div>
      <p class="links"><a routerLink="/scorecard">Scorecard</a> · <a routerLink="/governance">Governance log</a></p>
    }
  `
})
export class VersionsComponent implements OnInit {
  page: VersionPage | null = null;
  error = '';

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.versions().subscribe({
      next: (page) => (this.page = page),
      error: () => (this.error = 'The version history could not be loaded.')
    });
  }

  share(value: number | null): string {
    return value === null ? 'not run' : pct(value);
  }

  count(value: number | null): string {
    return value === null ? 'not run' : String(value);
  }

  ms(value: number | null): string {
    return value === null ? 'not run' : `${value.toFixed(1)} ms`;
  }
}
