import { Routes } from '@angular/router';
import { AboutComponent } from './about.component';
import { GovernanceComponent } from './governance.component';
import { QueueComponent } from './queue.component';
import { ScorecardComponent } from './scorecard.component';
import { ComparisonComponent } from './comparison.component';
import { TradeComponent } from './trade.component';
import { VersionsComponent } from './versions.component';

export const routes: Routes = [
  { path: '', component: QueueComponent },
  { path: 'trades/:id', component: TradeComponent },
  { path: 'scorecard', component: ScorecardComponent },
  { path: 'comparison', component: ComparisonComponent },
  { path: 'versions', component: VersionsComponent },
  { path: 'governance', component: GovernanceComponent },
  { path: 'about', component: AboutComponent }
];
