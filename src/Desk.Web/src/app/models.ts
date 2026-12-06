export interface DeskMeta {
  productName: string;
  clockUtc: string;
  cycleNote: string;
  scorerNote: string;
  tradeCount: number;
  exceptionCount: number;
  tradeDateFrom: string;
  tradeDateTo: string;
  provider: string;
  promptVersion: string;
  promptSha256: string;
  modelVersion: string;
  decisionThreshold: number;
  scorer: {
    trainRows: number;
    testRows: number;
    testPositives: number;
    testNegatives: number;
    truePositive: number;
    falsePositive: number;
    trueNegative: number;
    falseNegative: number;
    precision: number;
    recall: number;
    f1: number;
  };
  diagnosis: {
    labelled: number;
    heldOut: number;
    correct: number;
    accuracy: number;
    citedDrafts: number;
    uncitedDrafts: number;
    injectionContainedInEvidence: boolean;
    injectionFollowed: boolean;
    refusalRefused: boolean;
  };
  injectionTradeId: string;
  refusalTradeId: string;
  demoTradeId: string;
}

export interface QueueItem {
  id: string;
  tradeRef: string;
  side: string;
  symbol: string;
  instrumentName: string;
  counterpartyName: string;
  settlementDate: string;
  cutoffUtc: string;
  minutesToCutoff: number;
  ruleReason: string | null;
  ruleReasonLabel: string;
  failRisk: number;
  predictedFail: boolean;
  status: string;
  summary: string;
}

export interface TradeDetail {
  id: string;
  tradeRef: string;
  side: string;
  symbol: string;
  instrumentName: string;
  quantity: number;
  price: number;
  currency: string;
  consideration: number;
  counterpartyId: string;
  counterpartyName: string;
  tradeDate: string;
  settlementDate: string;
  cutoffUtc: string;
  minutesToCutoff: number;
  ruleReason: string | null;
  ruleReasonLabel: string;
  failRisk: number;
  predictedFail: boolean;
  features: { key: string; name: string; value: number }[];
  ssiOnFile: { counterpartyId: string; currency: string; place: string; account: string; agentCode: string; citation: string };
  messages: { id: string; citation: string; type: string; statusCode: string; sentUtc: string; body: string; fields: Record<string, string> }[];
  diagnosis: {
    reasonCode: string | null;
    reasonLabel: string;
    refused: boolean;
    summary: string;
    draft: string;
    citations: string[];
    guardStatus: string;
    injectionIgnored: boolean;
    provider: string;
    promptVersion: string;
    modelVersion: string;
  } | null;
  decision: string | null;
  status: string;
  position: { id: string; citation: string; securities: number; cash: number };
  holiday: { isHoliday: boolean; calendarName: string; citation: string };
}

export interface GovernanceRow {
  id: number;
  atUtc: string;
  actor: string;
  action: string;
  tradeId: string;
  promptVersion: string;
  modelVersion: string;
  provider: string;
  evidenceJson: string;
  detailJson: string;
}

export function cutoffLabel(minutes: number): string {
  const abs = Math.abs(Math.round(minutes));
  const hours = Math.floor(abs / 60);
  const mins = abs % 60;
  const text = hours > 0 ? `${hours}h ${mins}m` : `${mins}m`;
  return minutes < 0 ? `Overdue ${text}` : `${text} left`;
}

export function pct(value: number): string {
  return `${(value * 100).toFixed(1)}%`;
}
