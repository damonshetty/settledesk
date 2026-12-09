import { Component, OnInit } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { GovernanceRow } from './models';

@Component({
  selector: 'app-governance',
  imports: [RouterLink],
  template: `
    <section class="note">
      <p>The governance log is append-only. A decision records the person, the prompt version, the model version, and the evidence ids. Updating or deleting a row is rejected by the database. Promotion decisions are here too. <a routerLink="/versions">Versions</a> · <a routerLink="/about">Model card and risk register</a></p>
    </section>
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    <div class="log">
      @for (row of rows; track row.id) {
        <article>
          <header>
            <span class="mono">#{{ row.id }}</span>
            <strong>{{ row.action }}</strong>
            <span>{{ row.actor }}</span>
            @if (row.tradeId !== '-') {
              <a [routerLink]="['/trades', row.tradeId]">{{ row.tradeId }}</a>
            }
            <span class="quiet">{{ row.atUtc }}</span>
          </header>
          <p class="quiet">{{ row.provider }} · {{ row.promptVersion }} · {{ row.modelVersion }}</p>
          <p class="mono wrap">{{ row.evidenceJson }}</p>
          <p class="wrap">{{ row.detailJson }}</p>
        </article>
      }
    </div>
  `
})
export class GovernanceComponent implements OnInit {
  rows: GovernanceRow[] = [];
  error = '';

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.governance().subscribe({
      next: (rows) => (this.rows = rows),
      error: () => (this.error = 'The governance log could not be loaded.')
    });
  }
}
