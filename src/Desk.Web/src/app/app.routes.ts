import { Routes } from '@angular/router';
import { GovernanceComponent } from './governance.component';
import { QueueComponent } from './queue.component';
import { TradeComponent } from './trade.component';

export const routes: Routes = [
  { path: '', component: QueueComponent },
  { path: 'trades/:id', component: TradeComponent },
  { path: 'governance', component: GovernanceComponent }
];
