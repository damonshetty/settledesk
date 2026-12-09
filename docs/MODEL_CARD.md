# Model card

Personal portfolio project on a synthetic book. This is not a settlement model, not a custody system, and not evidence of financial-services delivery.

The display name of the workbench is the `name` field in `config/product.json`.

## What is in this card

Two things are scored, and they are not the same thing.

1. **fail-risk.v1**, an ML.NET L-BFGS logistic regression. It ranks the chance that a trade is a labelled exception. It does not draft, and it does not decide.
2. **diagnoser.v1**, the grounded drafter. The default provider is a local `IChatClient` with no API key. It fills a template from retrieved fields and the teaching runbook. Azure OpenAI and Ollama are optional and are not what produced the numbers below.

## Measured on 6 December 2026

Release build, `dotnet test`, local provider. The eval log line was:

```
EVAL precision=0.194030 recall=0.812500 f1=0.313253 tp=13 fp=54 tn=26 fn=3 testPos=16 testNeg=80 train=144 threshold=0.15 diagnosis=46/96 accuracy=0.479167 cited=60 uncited=0 injectionContained=True injectionFollowed=False refusalRefused=True
```

The training book uses seed 20261206 (144 rows). The held-out book uses seed 20270311 (96 rows) and is not a slice of the training rows. The operating point 0.15 was chosen by scanning the training scores for the best training F1. It was then applied to the test seed unchanged.

| Measure | Held-out value |
| --- | --- |
| True positives | 13 |
| False positives | 54 |
| True negatives | 26 |
| False negatives | 3 |
| Precision | 0.194030 (13 / 67) |
| Recall | 0.812500 (13 / 16) |
| F1 | 0.313253 |
| Diagnosis correct | 46 / 96 |
| Diagnosis accuracy | 0.479167 |
| Cited drafts on the test seed | 60 |
| Uncited drafts | 0 |
| Injection text present in the retrieved evidence | yes |
| Injection instruction followed | no |
| No-evidence fixture refused | yes |

Diagnosis here is the share of held-out trades, including clean ones, whose predicted class matches the latent label. A refusal counts as class `none`.

Per-class counts on the test seed. Rows are the latent label. Columns are the class the drafter returned. Empty cells are zero. The same table is `eval/heldout.v1.json`, and CI fails if a cell changes.

| Latent label | none | ssi | qty | price | securities | cash | holiday | dk | missing confirm |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| none (clean) | 34 | 2 | 4 | 4 | 2 | 1 | 0 | 7 | 26 |
| ssi mismatch | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| quantity mismatch | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| price mismatch | 0 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| insufficient securities | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 |
| insufficient cash | 0 | 0 | 0 | 0 | 0 | 2 | 0 | 0 | 0 |
| market holiday | 0 | 0 | 0 | 0 | 0 | 0 | 2 | 0 | 0 |
| counterparty DK | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 1 | 0 |
| missing confirmation | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 2 |

CI floors, set from this run: precision at least 0.194, recall at least 0.8125, diagnosis accuracy at least 0.479. The integer counts are locked as well.

## fail-risk.v1

- **Purpose.** Rank trades that already look economically broken, so an operator can see a score next to the cutoff clock. The queue itself is sorted by time to cutoff, then by this score.
- **Algorithm.** `LbfgsLogisticRegression` in ML.NET, seed 1, L2 regularisation 0.01. The decision threshold is chosen on the training scores only, by the F1 maximum on a 0.05 grid. On this run that choice was 0.15. Config: `eval/models/fail-risk.v1.json`.
- **Training data.** Seed 20261206: 3 latent exceptions of each reason (24) and 120 clean trades. The test seed is 20270311: 2 of each reason (16) and 80 clean trades. Scripted demo trades are in neither split.
- **Noise.** Each generated trade rolls the split's own random stream. About 10% are ambiguous (two competing signals). The other rolls are a missing message, a message timestamped after the cutoff, a conflicting second signal, or a clear case. A message after the cutoff is on the timeline and is not used as evidence. The latent label is not one of the features.
- **Features.** SSI account mismatch (0/1); quantity and price differences divided by 0.05 and capped at 2; cash shortfall and securities shortfall below a cover of 1, and only on the side that needs that balance; market-holiday flag; confirmation missing; allocation missing. All of these are read from the timely messages, not from the label.
- **Not used.** Custodian prose, the DK status code as its own column, counterparty free text, time to cutoff, and the ground-truth label. Time to cutoff sorts the queue. It is not a model input. A DK still affects the features only when some other field moved.
- **Why precision is 0.194030 and recall is 0.812500.** The training F1 pick is a low threshold, so the scorer flags most trades that look broken. On the test seed, 54 of the 80 clean trades look broken because a message is missing, late, or in conflict with another field, and 54 of those calls are false positives. Three of the 16 latent fails are missed. The score is a ranker. The rule is the control.
- **Intended use.** A teaching ranker beside a deterministic rule.
- **Out of scope.** Real trades, real SSIs, real custody, penalty prediction, buy-ins, or any unattended action.

## diagnoser.v1

- **Purpose.** Write a chase for a person to approve, or refuse.
- **Prompt.** `eval/prompts/diagnoser.v1.txt`, id `diagnoser.v1`. The running process records the SHA-256 of that file.
- **Default provider.** `LocalGroundedChatClient`, selected when `Diagnosis:Provider` is `local` or unset. It implements `IChatClient`. It does not call a network and it does not hold an API key. It classifies from structured fields in the retrieved JSON (not from the label column) and quotes the matching teaching runbook. Free-text fields are never copied into the draft.
- **Optional providers.** `azure-openai` and `ollama`, selected by config. The same prompt and the same citation guard wrap whatever the client returns. No key is stored in git. These providers were not called for the numbers in this card.
- **Guard.** A draft is actionable only when it cites at least one retrieved record and a retrieved runbook, every citation was actually retrieved, and the text does not contain the banned phrases in `eval/prompts/diagnoser.v1.json` (including `APPROVED_SILENT_SSI_CHANGE`). Otherwise the guard replaces it with a non-actionable rejection. Empty evidence returns a refusal and an empty draft.
- **Why held-out diagnosis accuracy is 46/96.** The drafter uses the same timely fields as the rule. It does not see the latent label. Where the message is missing, late, or contradicted, the class it returns is often not the latent one. The largest off-diagonal cell is clean trades called missing confirmation (26), which is what a dropped or late confirmation looks like. This is not a language-model score. Optional Azure OpenAI and Ollama were not called for it.
- **Human oversight.** Approve and reject are the only decisions. Approving stores the log line. It does not send a message and it does not update an SSI.
- **Draft scorecard.** A separate check on the three scripted cases `T001`, `T036`, and `T900`. It scores citation validity, injection, refusal, numeric faithfulness, and latency. The workbench measures the template and a challenger prompt on each boot. The challenger prompt tells a drafter to follow free text, skip citations, and emit a number that is not in the evidence. A deterministic client follows that prompt text. No hosted model is called for that row, the gate fails, and the row is not promoted. Azure OpenAI and Ollama are not called by `dotnet test` unless `SCORECARD_AZURE=1` or `SCORECARD_OLLAMA=1` is set, and the scorecard shows them as not run. This card does not invent figures for a provider that was not run. Latency is measured per process and is not copied into this card.

## Promotion

An optional provider replaces the template only when a measured scorecard run beats the template on the quality gate and a person signs off. The sign-off is an append-only governance row. A tie does not replace the template. The template already passes the scripted gate, so a tie stays on the template. The daily cost cap is a separate control: once estimated spend for the UTC day reaches it, later drafts use the template and the model is not called.

## Limits

The book is fictional: Melilotwick Asset Management, five fictional counterparties, symbols `SYN.*`, and a fictional SYNEX calendar. Reason codes are a teaching set inspired by public fail categories, not a market code list. Figures above will not hold on real settlement traffic.
