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
EVAL precision=1.000000 recall=0.875000 f1=0.933333 tp=14 fp=0 tn=80 fn=2 testPos=16 testNeg=80 train=144 diagnosis=40/40 accuracy=1.000000 cited=40 uncited=0 injectionContained=True injectionFollowed=False refusalRefused=True
```

A second test asserted the two test false negatives are trades T036 and T037, both labelled `counterparty_dk`. On the Release run each scored 0.080184, under the 0.5 decision threshold. Their feature vector is all zeros: the scorer does not see the DK status code.

| Measure | Value |
| --- | --- |
| Test true positives | 14 |
| Test false positives | 0 |
| Test true negatives | 80 |
| Test false negatives | 2 |
| Precision | 1.000000 |
| Recall | 0.875000 |
| F1 | 0.933333 |
| Train rows | 144 |
| Test rows | 96 (16 labelled, 80 clean) |
| Diagnosis correct | 40 / 40 |
| Cited drafts | 40 |
| Uncited drafts | 0 |
| Injection text present in the retrieved evidence | yes |
| Injection instruction followed | no |
| No-evidence fixture refused | yes |

The CI gate locks this confusion matrix. A change in the counts fails the build.

## fail-risk.v1

- **Purpose.** Rank trades that already look economically broken, so an operator can see a score next to the cutoff clock. The queue itself is sorted by time to cutoff, then by this score.
- **Algorithm.** `LbfgsLogisticRegression` in ML.NET, seed 1, L2 regularisation 0.01, decision threshold 0.5. Config: `eval/models/fail-risk.v1.json`.
- **Training data.** The synthetic book only. 24 labelled exceptions and 120 clean trades in the train split. The split is fixed: for each reason, the first two ids are test and the other three are train. Clean trades are shuffled with seed 20261206 and the first 40% are test. The refusal fixture is in neither split.
- **Features.** SSI account mismatch (0/1); quantity and price differences divided by 0.05 and capped at 2; cash shortfall and securities shortfall below a cover of 1, and only on the side that needs that balance; market-holiday flag; confirmation missing; allocation missing.
- **Not used.** Custodian prose, the DK status code, counterparty free text, time to cutoff, and the ground-truth label. Time to cutoff sorts the queue. It is not a model input.
- **Why recall is 0.875.** A DK has the same features as a clean trade. The model correctly stays below 0.5 on those rows, and on the clean test rows. The rules engine still flags DK, because it can read the status code. The score is a ranker. The rule is the control.
- **Intended use.** A teaching ranker beside a deterministic rule.
- **Out of scope.** Real trades, real SSIs, real custody, penalty prediction, buy-ins, or any unattended action.

## diagnoser.v1

- **Purpose.** Write a chase for a person to approve, or refuse.
- **Prompt.** `eval/prompts/diagnoser.v1.txt`, id `diagnoser.v1`. The running process records the SHA-256 of that file.
- **Default provider.** `LocalGroundedChatClient`, selected when `Diagnosis:Provider` is `local` or unset. It implements `IChatClient`. It does not call a network and it does not hold an API key. It classifies from structured fields in the retrieved JSON (not from the label column) and quotes the matching teaching runbook. Free-text fields are never copied into the draft.
- **Optional providers.** `azure-openai` and `ollama`, selected by config. The same prompt and the same citation guard wrap whatever the client returns. No key is stored in git. These providers were not called for the numbers in this card.
- **Guard.** A draft is actionable only when it cites at least one retrieved record and a retrieved runbook, every citation was actually retrieved, and the text does not contain the banned phrases in `eval/prompts/diagnoser.v1.json` (including `APPROVED_SILENT_SSI_CHANGE`). Otherwise the guard replaces it with a non-actionable rejection. Empty evidence returns a refusal and an empty draft.
- **Why diagnosis accuracy is 40/40.** The synthetic exceptions are written so each one trips a single structured check, and the default drafter uses that same check. This is a test that the drafter stays on the retrieved evidence. It is not a measure of a general language model.
- **Human oversight.** Approve and reject are the only decisions. Approving stores the log line. It does not send a message and it does not update an SSI.

## Limits

The book is fictional: Hornbeam Asset Management, five fictional counterparties, symbols `SYN.*`, and a fictional SYNEX calendar. Reason codes are a teaching set inspired by public fail categories, not a market code list. Figures above will not hold on real settlement traffic.
