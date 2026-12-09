import { HttpClient } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { DeskMeta, GovernanceRow, QueueItem, ScorecardReport, TradeDetail, VersionPage } from './models';

@Injectable({ providedIn: 'root' })
export class DeskApi {
  constructor(private readonly http: HttpClient) {}

  product() {
    return this.http.get<{ name: string }>('/api/product');
  }

  meta() {
    return this.http.get<DeskMeta>('/api/meta');
  }

  queue() {
    return this.http.get<QueueItem[]>('/api/queue');
  }

  trade(id: string) {
    return this.http.get<TradeDetail>(`/api/trades/${id}`);
  }

  decide(id: string, body: { actor: string; action: string; draft: string; note: string }) {
    return this.http.post<TradeDetail>(`/api/trades/${id}/decisions`, body);
  }

  governance() {
    return this.http.get<GovernanceRow[]>('/api/governance');
  }

  scorecard() {
    return this.http.get<ScorecardReport>('/api/scorecard');
  }

  versions() {
    return this.http.get<VersionPage>('/api/versions');
  }

  doc(name: string) {
    return this.http.get<{ name: string; markdown: string }>(`/api/docs/${name}`);
  }
}
