import { Component, OnInit } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { renderMarkdown } from './markdown';

@Component({
  selector: 'app-about',
  imports: [RouterLink],
  template: `
    <section class="note" id="mcp">
      <h2>About</h2>
      <p>Synthetic data. Personal portfolio project. Not a real settlement system.</p>
      <p>The read-only MCP server exposes <span class="mono">get_trade</span>, <span class="mono">get_ssi</span>, and <span class="mono">get_runbook</span>. The tools cannot write. Set <span class="mono">Mcp__ApiKey</span> before publishing the port. The local demo leaves it unset. Deploy notes are in the repository README.</p>
      <p class="links"><a routerLink="/governance">Governance log</a> · <a routerLink="/scorecard">Scorecard</a> · <a routerLink="/versions">Versions</a></p>
    </section>
    @if (error) {
      <p class="error">{{ error }}</p>
    }
    <article class="docs" [innerHTML]="modelCard"></article>
    <article class="docs" [innerHTML]="riskRegister"></article>
  `
})
export class AboutComponent implements OnInit {
  modelCard = '';
  riskRegister = '';
  error = '';

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.doc('model-card').subscribe({
      next: (doc) => (this.modelCard = renderMarkdown(doc.markdown)),
      error: () => (this.error = 'The model card could not be loaded.')
    });
    this.api.doc('risk-register').subscribe({
      next: (doc) => (this.riskRegister = renderMarkdown(doc.markdown)),
      error: () => (this.error = 'The risk register could not be loaded.')
    });
  }
}
