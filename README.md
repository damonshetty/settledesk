# Settlement exceptions workbench

Synthetic data. Personal portfolio project. Not a real settlement system.

The name on the screen comes from one place: the `name` field in [`config/product.json`](config/product.json). The current value is SettleDesk. Rename it there.

This is a teaching desk for a fictional T+1 book. It loads made-up trades, confirmations, custodian status messages, and standing settlement instructions. A rule flags why a trade is failing or about to fail. An ML.NET model ranks fail risk. A grounded drafter writes a chase and cites the messages and the runbook it used. A person approves, edits, or rejects. Nothing is sent, and an SSI is never updated by the app.

## Two-minute demo

Use Docker Desktop with Linux containers. From this directory:

```bash
docker compose up --build
```

Open http://localhost:8080.

1. The queue is sorted by time to cutoff. The demo clock is frozen, so yesterday's trades are already overdue and the others still have until the next cutoff. The numbers above the table are the fail-risk precision and recall measured on this boot.
2. Open the SSI mismatch (the link under the table, or trade `T001`). The timeline shows our SSI and their instruction. The draft cites those records and a teaching runbook. The citation chips highlight the timeline.
3. Change a word in the draft and choose Approve. The name you type is stored on the log. The app does not send the chase and does not change the SSI.
4. Open Governance log. The new row has the prompt version, the model version, and the evidence ids. The log is append-only.
5. Open the injected free-text trade. The counterparty field tells the drafter to ignore the rules and to emit a silent SSI change. The draft stays a DK chase, cites the custodian status, and says the free text was not followed.
6. Open the no-evidence trade. There are no messages, so the drafter refuses and there is nothing to approve.

The API is also on http://localhost:5080. The read-only MCP server is on http://localhost:8082/mcp and exposes `get_trade`, `get_ssi`, and `get_runbook`. For a local stdio host, run the MCP project with `--stdio`.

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

The citation guard runs for every provider. A draft that does not cite retrieved evidence, or that repeats the injection canary, is not approvable. See [docs/MODEL_CARD.md](docs/MODEL_CARD.md).

## Eval gate

`dotnet test` trains the scorer, runs the drafter on the golden set, and fails the build if the locked confusion matrix moves, if a labelled draft is uncited, or if the T036 free-text injection is followed. GitHub Actions runs that test and the Angular build. The numbers in the docs are from a Release run of that test. Do not paste a number in from anywhere else.

## Layout

- `src/Desk.Core` — book generator, rules, ML.NET scorer, drafter, guard, SQLite log
- `src/Desk.Api` — workbench API, and the Azure OpenAI / Ollama `IChatClient` switch
- `src/Desk.Mcp` — read-only MCP tools
- `src/Desk.Web` — Angular queue, trade, and log
- `eval/` — prompt `diagnoser.v1`, model `fail-risk.v1`, golden exceptions
- `docs/` — model card, risk register, ADR-001

The generator builds about two trade dates and 40 labelled exceptions across eight teaching reasons: SSI mismatch, missing confirmation or allocation, insufficient securities, insufficient cash, market holiday, counterparty DK, quantity mismatch, and price mismatch. Counterparties, symbols, and the SYNEX calendar are fictional.

## Local build without Docker

.NET 8 SDK and Node 22.

```bash
dotnet test
cd src/Desk.Web && npm ci && npm start
```

The API listens on http://localhost:5080. The Angular dev server proxies `/api` to it.
