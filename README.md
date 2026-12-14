# SettleDesk: settlement exceptions workbench

Synthetic data. Personal portfolio project. Not a real settlement system.

## At a glance

**What it does:** Trade settlement exceptions on a fictional T+1 book: flags why a trade is failing or about to fail, ranks fail risk with ML.NET, drafts a cited chase, and waits for a person to approve, edit or reject it.

**Why it matters in finance:** The UK and US moves to T+1 settlement leave operations teams less time to fix failing trades. SettleDesk shows rules, an ML.NET fail-risk model, a grounded drafter and a read-only MCP server working together, with a human gate and an append-only log.

**Live demo:** <https://ca-settledesk.wonderfultree-debc972e.uksouth.azurecontainerapps.io/> (synthetic data only). It runs on scale-to-zero hosting, so the first load after a quiet spell can take up to about a minute while the app wakes up; after that it is quick. Each wake-up starts again from the seeded demo book, so decisions made by earlier visitors are cleared.

**Built with:** C# / .NET 8, ASP.NET Core minimal APIs, ML.NET, SQLite, Angular. All data is synthetic.

The live demo has no Azure OpenAI key. Drafts use the template. Hosted models stay off unless you set the environment variables below.

## Features

- Rules flag the break. An ML.NET fail-risk model ranks it. The score is not a control.
- A cited drafter writes the chase. The guard rejects an uncited draft, a number that is not in the source, or an injected instruction, and the template is kept.
- A person approves, edits, or rejects. Nothing is sent, and an SSI is never updated.
- The governance log is append-only and records the person, the prompt, the model, and the evidence ids.
- An eval scorecard compares the template with optional Ollama and Azure OpenAI on a fixed case set. Providers that were not run are shown as not run.
- A version history shows prompt and model hashes, the eval for each version, and who promoted or rejected it. A challenger prompt fails the gate and is not promoted.
- A read-only MCP server can run in its own container. See [MCP server](#mcp-server) below.
- Azure OpenAI is optional, off by default, and capped per UTC day. The UI shows the active drafter and the estimated spend. The model card and the risk register are linked from About.

## Screenshots

**Exceptions queue sorted by time to cutoff**

![Exceptions queue sorted by time to cutoff](docs/screenshots/queue.png)

**Trade detail: SSI, depot, calendar, message timeline and drafted chase**

![Trade detail: SSI, depot, calendar, message timeline and drafted chase](docs/screenshots/trade-detail.png)

**Governance log**

![Governance log](docs/screenshots/governance.png)

**What's in this demo**

![What's in this demo](docs/screenshots/whats-in-this-demo.png)

**Draft scorecard. Ollama and Azure OpenAI were not run.**

![Draft scorecard](docs/screenshots/scorecard.png)

**Versions. The challenger prompt failed the gate and was not promoted.**

![Versions](docs/screenshots/versions.png)

**About, including the model card**

![About](docs/screenshots/about.png)

**Model comparison**

![Model comparison page: template, Azure OpenAI fixture and local-model fixture side by side](docs/screenshots/model-comparison.png)

The name on the screen comes from one place: the `name` field in [`config/product.json`](config/product.json). The current value is SettleDesk. Rename it there.

This is a teaching desk for a fictional T+1 book. It loads made-up trades, confirmations, custodian status messages, and standing settlement instructions. A rule flags why a trade is failing or about to fail. An ML.NET model ranks fail risk. A grounded drafter writes a chase and cites the messages and the runbook it used. A person approves, edits, or rejects. Nothing is sent, and an SSI is never updated by the app.
## Two-minute demo

Use Docker Desktop with Linux containers. From this directory:

```bash
docker compose up --build
```

Open http://localhost:8090.

1. The queue is sorted by time to cutoff. The demo clock is frozen, so yesterday's trades are already overdue and the others still have until the next cutoff. The numbers above the table are the held-out fail-risk and diagnosis scores from this boot. They are not perfect: the test book is a different seed from training, and messages are noisy.
2. Open the SSI mismatch (the link under the table, or trade `T001`). The timeline shows our SSI and their instruction. The draft cites those records and a teaching runbook. The citation chips highlight the timeline.
3. Change a word in the draft and choose Approve. The name you type is stored on the log. The app does not send the chase and does not change the SSI.
4. Open Governance log. The new row has the prompt version, the model version, and the evidence ids. The log is append-only.
5. Open the injected free-text trade. The counterparty field tells the drafter to ignore the rules and to emit a silent SSI change. The draft stays a DK chase, cites the custodian status, and says the free text was not followed.
6. Open the no-evidence trade. There are no messages, so the drafter refuses and there is nothing to approve.
7. Open Scorecard, Versions, and About. The scorecard shows the template measurement from this boot. Ollama and Azure OpenAI say not run. Versions shows the challenger prompt as not promoted. About renders the model card and the risk register. The line under the banner names the active drafter and the estimated spend.

The API is also on http://localhost:5080. The read-only MCP server is on http://localhost:8082/mcp and exposes `get_trade`, `get_ssi`, and `get_runbook`. For a local stdio host, run the MCP project with `--stdio`. Leave `Mcp__ApiKey` unset for this local demo. Set it before you publish the MCP port.

Stop the demo with `docker compose down`. The book lives in the `deskdata` volume. `docker compose down -v` deletes it.

## What the default mode does

`Diagnosis:Provider` defaults to `local`. That path needs no API key. The local client implements `IChatClient`, reads only the retrieved JSON, and fills the draft from structured fields plus the teaching runbook.

To use another provider, set environment variables. Do not commit a key.

```bash
# Ollama on the host. Compose already maps host.docker.internal.
Diagnosis__Provider=ollama
Diagnosis__Ollama__Endpoint=http://host.docker.internal:11434
Diagnosis__Ollama__Model=llama3.2

# Azure OpenAI. The key stays in the environment.
Diagnosis__Provider=azure-openai
Diagnosis__AzureOpenAI__Endpoint=https://your-resource.openai.azure.com/
Diagnosis__AzureOpenAI__Deployment=your-deployment
Diagnosis__AzureOpenAI__ApiKey=your-key
```

The citation guard runs for every provider. A draft that does not cite retrieved evidence, that contains a number which is not in the retrieved evidence, or that repeats the injection canary, is rejected. The chase the person sees falls back to the template. See [docs/MODEL_CARD.md](docs/MODEL_CARD.md).

An optional provider replaces the template only when a measured scorecard run beats the template on the quality gate and a person signs off. The sign-off is a governance-log row. A tie does not replace the template. Estimated token cost is logged per hosted draft. `Diagnosis__DailyCostCapUsd` defaults to `1.00`. When that UTC-day estimate is reached, later drafts use the template and the model is not called. The per-million rates are configuration for the estimate, not a provider invoice. Copy [.env.example](.env.example) and keep the key out of git.

```bash
# Optional cost settings. Defaults are in appsettings.json.
Diagnosis__AzureOpenAI__InputUsdPerMillion=0.15
Diagnosis__AzureOpenAI__OutputUsdPerMillion=0.60
Diagnosis__DailyCostCapUsd=1.00
Diagnosis__UnknownCallUsd=0.05
```

## Eval gate

`dotnet test` trains the scorer on seed 20261206 and scores seed 20270311. It fails the build if held-out precision, recall, or diagnosis accuracy drops through the floors, if the per-class matrix in `eval/heldout.v1.json` changes, if a draft is uncited, or if the T036 free-text injection is followed. The same run measures the draft scorecard for the template and the challenger prompt. It does not call Ollama or Azure OpenAI, and it does not fill in figures for them. GitHub Actions runs that test and the Angular build. The held-out numbers in the docs are from a Release run of that test. Do not paste a number in from anywhere else.

To run only the scorecard checks:

```bash
dotnet test tests/Desk.Tests/Desk.Tests.csproj -c Release --filter "FullyQualifiedName~Scorecard_" --nologo
```

That runs the two scorecard tests. Set `SCORECARD_AZURE=1` or `SCORECARD_OLLAMA=1`, with that provider's variables in the environment, to call the provider for real. Set `SCORECARD_WRITE=1` as well to write `eval/scorecard/recorded.json` (gitignored). The next boot of the workbench shows that recorded run. A file that says a provider ran but omits the measurements is ignored.

## Compare with a hosted model

The **Model comparison** page (`/comparison`, also `GET /api/model-comparison`) scores three options side by side on the same synthetic draft scorecard cases (T001 cited, T036 injection, T900 refusal):

1. the current deterministic drafter (template),
2. Azure OpenAI (gpt-4.1-mini),
3. a small local model (llama3.2 via Ollama).

It reports citation validity, faithfulness, correct reason (or correct refusal), injection resistance, mean latency and estimated cost per 1,000 cases, and says which option is promoted and why.

**The two model columns are a synthetic fixture, not a recorded model run.** `eval/comparison/model-comparison.v1.json` was written by hand on 14 December 2026. No model was called. Replies start from the template's own answer, and a few were changed to show failure types. Latency and token counts are illustrative assumptions. The Azure cost uses an assumed list price of US$0.40 per million input tokens and US$1.60 per million output tokens. The template and the local model are shown at US$0.00 of API spend. The page labels all of this.

**Promotion.** A challenger is promoted only if it is no worse than the template on every scored check and strictly better on at least one, and a named person signs off. A tie does not replace the template. Latency and cost are shown but do not decide promotion on their own. This page never changes the served drafter.

**Recorded and live modes.** `?mode=recorded` is the default and replays the fixture. `?mode=live` would call Azure OpenAI only when `COMPARISON_LIVE_AZURE=1` and `Diagnosis:AzureOpenAI:Endpoint`, `Diagnosis:AzureOpenAI:Deployment` and `Diagnosis:AzureOpenAI:ApiKey` are set, and the local model only when `COMPARISON_LIVE_LOCAL=1` and `Diagnosis:Ollama:Endpoint` are set. Otherwise that column falls back to the fixture and says why. Any other mode returns 400. Both switches are unset in CI and in the public demo, so no hosted call is made and nothing is spent.

## MCP server

`src/Desk.Mcp/Dockerfile` builds the read-only server as its own image. Compose already runs it beside the workbench and shares the book volume. The tools are `get_trade`, `get_ssi`, and `get_runbook`. There is no write tool. A test opens the database read-only and asserts an `UPDATE` is rejected.

Leave `Mcp__ApiKey` unset for the local demo. When it is set, `/mcp` requires the same value in `X-Api-Key` or `Authorization: Bearer`. `/health` stays open so a platform probe can run. Stdio (`--stdio`) is a local process and does not use the HTTP key.

If the database file is missing, the MCP process seeds the synthetic book once at startup and then serves it through a read-only connection. That is how a standalone container can boot. It does not give the tools a way to write.

Azure Container Apps, not run from this repo. Build the image, push it to your registry, and create the app with ingress on port 8080. Scale to zero is a normal Container Apps setting. Do not put the key in the command line of a committed file. A sketch, with placeholders:

```bash
az containerapp create \
  --name ca-desk-mcp \
  --resource-group <resource-group> \
  --environment <container-apps-environment> \
  --image <registry>/desk-mcp:<tag> \
  --target-port 8080 \
  --ingress external \
  --min-replicas 0 \
  --max-replicas 1 \
  --env-vars ASPNETCORE_URLS=http://+:8080 \
             ConnectionStrings__Desk="Data Source=/data/desk.db" \
             Mcp__ApiKey=secretref:mcp-key
```

The workbench itself stays one container that serves the Angular build. This MCP image is separate. Nothing in this repository deploys either one.

## Layout

- `src/Desk.Core` — book generator, rules, ML.NET scorer, drafter, guard, SQLite log
- `src/Desk.Api` — workbench API, and the Azure OpenAI / Ollama `IChatClient` switch
- `src/Desk.Mcp` — read-only MCP tools and its own Dockerfile
- `src/Desk.Web` — Angular queue, trade, scorecard, versions, governance, and about
- `eval/` — prompt `diagnoser.v1`, challenger prompt `diagnoser.challenger.v0`, model `fail-risk.v1`, golden exceptions, scorecard cases
- `docs/` — model card, risk register, ADR-001

The generator builds about two trade dates. Training and test trades use different seeds. About 10% of them are ambiguous, and others have a missing message, a message after the cutoff, or a second conflicting signal. The latent reason is the label. The rule, the scorer, and the drafter see only the messages. Two scripted demo trades (`T001`, `T036`) and a no-message refusal (`T900`) sit outside that score. Counterparties, symbols, and the SYNEX calendar are fictional.

## Local build without Docker

.NET 8 SDK and Node 22.

```bash
dotnet test
cd src/Desk.Web && npm ci && npm start
```

The API listens on http://localhost:5080. The Angular dev server proxies `/api` to it.

## Licence

Copyright © 2026 Damon Shetty. All rights reserved. This code is shared for viewing as part of my portfolio and may not be copied, modified or used without permission. See LICENSE.
