import { Component, OnInit } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { DeskApi } from './desk-api.service';
import { DeskMeta } from './models';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <div class="shell">
      <header>
        <a class="brand" routerLink="/">{{ name }}</a>
        <span class="pill">Synthetic book</span>
        <nav>
          <a routerLink="/" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }">Queue</a>
          <a routerLink="/scorecard" routerLinkActive="on">Scorecard</a>
          <a routerLink="/comparison" routerLinkActive="on">Model comparison</a>
          <a routerLink="/versions" routerLinkActive="on">Versions</a>
          <a routerLink="/governance" routerLinkActive="on">Governance</a>
          <a routerLink="/about" routerLinkActive="on">About</a>
        </nav>
        @if (meta) {
          <p class="clock">Demo clock {{ meta.clockUtc }}</p>
        }
      </header>
      <p class="banner">Synthetic data. Personal portfolio project. Not a real settlement system.</p>
      @if (meta) {
        <p class="provider-line">{{ meta.drafter.summary }}</p>
      }
      <router-outlet />
    </div>
  `
})
export class AppComponent implements OnInit {
  name = 'Settlement workbench';
  meta: DeskMeta | null = null;

  constructor(private readonly api: DeskApi) {}

  ngOnInit(): void {
    this.api.product().subscribe((product) => {
      this.name = product.name;
      document.title = product.name;
    });
    this.api.meta().subscribe((meta) => (this.meta = meta));
  }
}
