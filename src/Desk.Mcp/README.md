# Read-only MCP server

This project is the read-only tool server. It exposes `get_trade`, `get_ssi`, and `get_runbook`. It has no write tool. The workbench image is separate and still serves the Angular build.

## Local

From the repository root, `docker compose up --build` starts this server on http://localhost:8082/mcp and shares the book volume with the API. For stdio, run this project with `--stdio`. Stdio does not use the HTTP key.

If the database file is missing, startup seeds the synthetic book and then opens it read-only for the tools.

## Access

Leave `Mcp__ApiKey` unset for a local demo. When it is set, every path except `GET /health` requires the same value in `X-Api-Key` or `Authorization: Bearer`. A wrong or missing key returns 401. Do not commit the key. The placeholder is in `.env.example` at the repository root.

## Azure Container Apps

Build `src/Desk.Mcp/Dockerfile` and push the image yourself. This repository does not deploy it. Ingress is port 8080. Scale to zero is a normal Container Apps setting. Store the key as a secret reference.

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

`/health` stays open so the platform probe can run.
