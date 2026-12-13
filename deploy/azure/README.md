# TicketFlow on Azure Container Apps (Bicep)

Infrastructure as code for running TicketFlow on Azure Container Apps, plus a manual GitHub Actions
workflow ([`.github/workflows/deploy-azure.yml`](../../.github/workflows/deploy-azure.yml)).

The goal is a cheap, on-demand demo: deploy it, show it, delete the resource group. It's not a production
setup, see [what would change for production](#what-would-change-for-production).

> Nothing in this repo creates Azure resources by itself. The workflow is `workflow_dispatch` only, and the
> commands below that touch Azure are marked **run only if you decide to deploy**.

## Architecture

```mermaid
flowchart LR
    user([Browser]) -->|HTTPS| web
    user -->|HTTPS /health, direct API| api

    subgraph rg[Resource group]
        subgraph cae[Container Apps environment - Consumption]
            web[web<br/>nginx + SPA<br/>external ingress]
            api[api<br/>ASP.NET Core + SignalR<br/>external ingress, WebSockets]
            worker[worker<br/>outbox + consumers<br/>no ingress, min 1]
            rabbit[rabbitmq<br/>internal TCP 5672]
            redis[redis - optional<br/>internal TCP 6379]
            mail[mailpit<br/>internal TCP 1025]
            job[[migrate job<br/>api image --migrate-only<br/>manual trigger]]
        end
        pg[(PostgreSQL Flexible Server<br/>B1ms, 32 GiB)]
        kv[Key Vault<br/>RBAC]
        id[One managed identity<br/>per app]
        law[Log Analytics<br/>30 days, daily cap]
        budget[/Budget + e-mail alert/]
    end

    web -->|/api, /hubs - https://api FQDN| api
    api --> pg
    api --> rabbit
    api -.-> redis
    worker --> pg
    worker --> rabbit
    worker -->|SMTP| mail
    job --> pg
    id -->|Key Vault Secrets User<br/>on that app's secrets only| kv
    cae -.->|secret refs via identity| kv
    cae -.->|console + system logs| law
```

What each piece is and why:

- **Environment:** workload-profiles with the Consumption profile only, no VNet. No fixed fee, you pay per
  vCPU-second and GiB-second while replicas run.
- **api:** external ingress (WebSockets work), min 1, max 2 replicas. SignalR clients keep sockets open and
  each replica consumes its own RabbitMQ queue for the realtime fan-out. Min 1 avoids a .NET cold start on
  the first request. `apiMinReplicas = 0` also works and is cheaper (the SPA reconnects, and with no replica
  there's nobody to notify). No sticky sessions needed, the SPA uses `skipNegotiation` + WebSockets.
- **web:** external ingress, min 0. nginx starts in about a second and proxies `/api` and `/hubs` to
  `https://<api FQDN>` through the `API_UPSTREAM` env var (see [nginx change](#nginx-api-upstream)).
- **worker:** no ingress, min = max = 1. It polls the outbox and consumes queues, and with no HTTP traffic to
  wake it, it has to stay up. More replicas would be safe (`FOR UPDATE SKIP LOCKED`, competing consumers).
- **rabbitmq:** a container app (`rabbitmq:4-alpine`) with internal TCP ingress on 5672, one replica. Azure
  has no managed RabbitMQ, see [below](#rabbitmq-redis-and-mailpit-as-containers).
- **redis** (optional, `deployRedis`): internal TCP 6379, password, 128 MB LRU, no persistence. It's the
  shared HybridCache L2 behind `ConnectionStrings__Redis`. Without it each API replica caches in memory
  and the app works the same with more DB reads.
- **mailpit** (`deployMailpit`): internal TCP 1025. The worker sends ticket e-mails over plain SMTP, so a
  sink is the safe choice for a demo.
- **migrate job:** a Container Apps Job, manual trigger, the api image with `--migrate-only`. Same idea as
  the Kubernetes `db-migrate` Job: migrations run once per release, before the rollout. It's the only one with the
  server admin's connection string: it creates `ticketflow_app`, the limited account of the API and the worker
  ([details](../../docs/features/database-account.md)). On the first deployment the apps stay unready until it has run.
- **PostgreSQL:** Flexible Server, Burstable B1ms, 32 GiB, PG 17, no HA, 7-day backups. Cheapest useful
  tier, and it can be stopped when idle.
- **Key Vault:** RBAC mode, soft delete 7 days, no purge protection. Holds the Postgres password and
  connection strings, the JWT key, the QR ticket key (API and migrate job only, never the worker), the
  RabbitMQ password, and the Redis and registry secrets when used. Every app has its own
  user-assigned managed identity with Key Vault Secrets User on exactly the secrets it uses, so code running
  inside the API or the worker can't ask the vault for the owner's connection string, and the worker can't read the
  signing keys. Mailpit has no secrets and no identity.
- **Log Analytics:** PerGB2018, 30 days, daily cap 0.5 GB. Gets console and system logs.
- **Budget:** 5 USD per month on the resource group, alerts at 80 % actual and 100 % forecast. It only
  alerts, it never stops anything.

Resources are tagged `application`, `environment`, `managedBy` plus whatever is in the parameter file.
Container apps also get a `component` tag, which the workflow uses to find running images. Names come from
`prefix` and `environmentName` (e.g. `tf-demo-api`). Key Vault and PostgreSQL get a short `uniqueString`
suffix because their names are global.

### PostgreSQL networking

The server uses public access restricted to Azure services (the `0.0.0.0` firewall rule) with TLS required
(`Ssl Mode=Require`). VNet integration would need a VNet-injected environment, a delegated subnet and a
private DNS zone: more moving parts and slower teardown, for a demo that lives a few hours. The catch is
that the `0.0.0.0` rule lets in any Azure-hosted IP, including other tenants, so only the generated
password and TLS protect it. Production should use private networking.

Connection limits: B1ms allows about 50 connections. The pool is `Maximum Pool Size=10` per process, so
(2 api + 1 worker) x 10 + migrate job 10 = 40. If you raise `apiMaxReplicas`, lower `postgresMaxPoolSize`
or pick a bigger SKU. Same reasoning as the pool sizes in `docker-compose.yml` (40) and `deploy/k8s` (20).

### Secrets

Nothing secret is committed. `main.bicepparam` reads values with `readEnvironmentVariable()`, and the
workflow fills those from GitHub environment secrets. Bicep writes them to Key Vault. The container apps hold
Key Vault references (`keyVaultUrl` + identity), never values. `ConnectionStrings__Postgres` is stored whole,
the way the app expects it.

Payments are simulated unless the `PAYMENTS_PROVIDER` variable is `Stripe`. Then `STRIPE_SECRET_KEY` (API and
worker) and `STRIPE_WEBHOOK_SECRET` (API only) go to Key Vault like the other secrets, and in the Stripe dashboard
(test mode) you add a webhook endpoint `https://<web URL>/api/payments/stripe/webhook` for the events
`checkout.session.completed` and `checkout.session.async_payment_succeeded`. Its signing secret is
`STRIPE_WEBHOOK_SECRET`. The API gets `Payments__PublicWebUrl` = the web app's URL, computed from the app name and
the environment domain. See [payments](../../docs/features/payments.md).

Images come from GHCR. Public packages need nothing. For private ones set `GHCR_USERNAME` and `GHCR_TOKEN`
(a PAT with `read:packages`), which is stored in Key Vault and used as the registry password.

### Observability

Container stdout/stderr (the Serilog console) and system events go to Log Analytics. Query
`ContainerAppConsoleLogs_CL` and `ContainerAppSystemLogs_CL`. Trace export is off by default
(`otlpEndpoint = ''`), since the app only exports OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. For
distributed traces you could use the managed OpenTelemetry agent of Container Apps
(`openTelemetryConfiguration` on the environment) with an Application Insights destination, or run an
OpenTelemetry Collector container app and point `otlpEndpoint` at it. I haven't built either. Application
Insights is billed per GB, so keep sampling on.

### nginx API upstream

Locally the web image proxies to `http://api:8080`. In Azure it has to reach the API app's FQDN over HTTPS.
What changed:

- `web/nginx.conf` became `web/nginx.conf.template`. The official nginx image renders
  `/etc/nginx/templates/*.template` with `envsubst` on start.
- `web/Dockerfile` sets `API_UPSTREAM=http://api:8080` by default, so docker compose and Kubernetes behave as
  before. It also sets `NGINX_ENVSUBST_FILTER=^API_UPSTREAM$` so nginx's own `$variables` are left alone.
- The proxy sends `Host: $proxy_host` (the upstream's own name) because Container Apps routes by Host header,
  and sets `proxy_ssl_server_name on` for SNI. The browser's host still goes along as `X-Forwarded-Host`.

## One-time setup

> Run only if you decide to deploy. These need `az login` and create (free) identity objects plus a
> resource group. Replace the placeholders.

```bash
SUB=<subscription-id>
RG=rg-ticketflow-demo
LOCATION=westeurope
REPO=kamil34/ticketflow

az login
az account set --subscription "$SUB"

# Resource providers (once per subscription)
for p in Microsoft.App Microsoft.OperationalInsights Microsoft.DBforPostgreSQL Microsoft.KeyVault \
         Microsoft.ManagedIdentity Microsoft.Consumption; do az provider register -n "$p"; done

az group create -n "$RG" -l "$LOCATION" --tags application=ticketflow environment=demo

# App registration + service principal for GitHub Actions (OIDC, no client secret)
APP_ID=$(az ad app create --display-name gh-ticketflow-deploy --query appId -o tsv)
az ad sp create --id "$APP_ID"

# Trust tokens from the "demo" GitHub environment of this repo only
az ad app federated-credential create --id "$APP_ID" --parameters "{
  \"name\": \"github-env-demo\",
  \"issuer\": \"https://token.actions.githubusercontent.com\",
  \"subject\": \"repo:$REPO:environment:demo\",
  \"audiences\": [\"api://AzureADTokenExchange\"]
}"

# Least privilege on the resource group only:
#   Contributor - create resources, write Key Vault secrets (control plane), budgets
#   Role Based Access Control Administrator - the "Key Vault Secrets User" assignments for the managed identities
SCOPE="/subscriptions/$SUB/resourceGroups/$RG"
az role assignment create --assignee "$APP_ID" --role Contributor --scope "$SCOPE"
az role assignment create --assignee "$APP_ID" --role "Role Based Access Control Administrator" --scope "$SCOPE"
```

Then in the repo under Settings, Environments, `demo`:

- Required reviewers: add yourself, so every deployment waits for approval.
- Variables: `AZURE_CLIENT_ID` (= `$APP_ID`), `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`,
  `AZURE_RESOURCE_GROUP` (= `$RG`), optionally `BUDGET_ALERT_EMAIL`.
- Secrets: `POSTGRES_ADMIN_PASSWORD` and `RABBITMQ_PASSWORD` (12+ chars), `POSTGRES_APP_PASSWORD` (12+ chars,
  no spaces, quotes or semicolons), `JWT_SIGNING_KEY` and `TICKETS_SIGNING_KEY` (32+ chars, different values), optionally `REDIS_PASSWORD`, `GHCR_USERNAME`, `GHCR_TOKEN`,
  and `STRIPE_SECRET_KEY` + `STRIPE_WEBHOOK_SECRET` with the variable `PAYMENTS_PROVIDER = Stripe`.

```bash
gh secret set POSTGRES_ADMIN_PASSWORD --env demo --body "$(openssl rand -base64 24)"
gh secret set POSTGRES_APP_PASSWORD   --env demo --body "$(openssl rand -hex 24)"
gh secret set RABBITMQ_PASSWORD       --env demo --body "$(openssl rand -hex 16)"
gh secret set JWT_SIGNING_KEY         --env demo --body "$(openssl rand -base64 48)"
gh secret set TICKETS_SIGNING_KEY     --env demo --body "$(openssl rand -base64 48)"  # rotating it invalidates QR codes
gh secret set REDIS_PASSWORD          --env demo --body "$(openssl rand -hex 16)"     # only if you deploy Redis
```

No Azure credentials are stored in GitHub. `azure/login` swaps the workflow's OIDC token for an Entra ID token.

## Deploy

Actions, Deploy to Azure, Run workflow. Pick the environment, an image tag (a commit SHA built by CI, or
`latest`) and whether to deploy Redis. After approval the job does:

1. What-if, to show the planned changes.
2. Deploy Bicep (infra and app config). The apps keep the images they're running. Only the migrate job gets
   the new API image. On the very first deployment the new images are used directly.
3. Migrations: starts the `migrate` job and waits for `Succeeded`.
4. Roll out: `az containerapp update --image` for api, worker and web, each making a new revision.
5. Smoke test: `GET <api>/health/ready` and `GET <web>/`. The URL goes in the run summary.

To validate offline, no Azure account needed (`python3 deploy/check.py` does it together with the Kubernetes and compose
files, and fails when an app could read a secret it shouldn't):

```bash
brew install azure/bicep/bicep          # or another official Bicep CLI install method
bicep build  deploy/azure/main.bicep --stdout > /dev/null
bicep lint   deploy/azure/main.bicep
POSTGRES_ADMIN_PASSWORD=x-offline-123 POSTGRES_APP_PASSWORD=x-offline-456 JWT_SIGNING_KEY=offline-offline-offline-offline-0123 \
TICKETS_SIGNING_KEY=offline-offline-offline-offline-4567 RABBITMQ_PASSWORD=x-offline-123 \
  bicep build-params deploy/azure/main.bicepparam --stdout > /dev/null
```

## Tear down

> Run only if you deployed. Deleting the resource group removes everything in it, including the budget.

```bash
KV=$(az keyvault list -g "$RG" --query "[0].name" -o tsv)
az group delete -n "$RG" --yes
# Key Vault is soft-deleted (7 days). Purge it so the name is free for the next deployment into the same RG:
az keyvault purge -n "$KV"
# Optional: remove the GitHub deploy identity
az ad app delete --id "$APP_ID"
```

To pause instead: `az postgres flexible-server stop -g "$RG" -n <server>` (Azure starts a stopped server
again after 7 days), and/or `apiMinReplicas = 0`. The worker, RabbitMQ and Mailpit keep running, so pausing
costs more than deleting.

## Cost estimate

> All prices are approximate. They vary by region and currency, change over time and assume pay-as-you-go
> list prices. Check the [Azure pricing calculator](https://azure.microsoft.com/pricing/calculator/) before
> deploying. These are rough ranges, not quotes.

Defaults: api 0.5 vCPU / 1 GiB (min 1), worker 0.5 / 1 GiB, rabbitmq 0.5 / 1 GiB, mailpit 0.25 / 0.5 GiB, web
0.25 / 0.5 GiB (min 0). That's about 1.75 vCPU and 3.5 GiB always on. Container Apps Consumption has a monthly
free grant per subscription, and an always-on demo burns through it within days.

Running 24/7 for a month: Container Apps roughly 60-140 USD, PostgreSQL B1ms with 32 GiB roughly 15-25 USD,
Log Analytics 0-15 USD (capped at 0.5 GB/day), Key Vault, identity and budget under 1 USD. Total around
80-180 USD a month.

An on-demand demo (deploy, about 3 hours, delete) stays inside the free grant, PostgreSQL is billed hourly
and comes to well under 1 USD, so around 0-2 USD per session.

The 5 USD budget is sized for on-demand demos. 24/7 will blow past it and the alert e-mail will tell you.
To cut 24/7 cost: run the worker and RabbitMQ at 0.25 vCPU / 0.5 GiB (watch RabbitMQ's memory watermark),
use `apiMinReplicas = 0` and `deployMailpit = false`, and stop PostgreSQL between demos.

## RabbitMQ, Redis and Mailpit as containers

**RabbitMQ.** Azure has no managed one. Marketplace offers and AKS operators cost a lot more than one small
container. The managed Azure option is Service Bus, and switching would mean:

- replacing the messaging adapter (`RabbitMQ.Client` to `Azure.Messaging.ServiceBus`),
- turning the topic exchange into a Service Bus topic with one subscription per consumer, and the per-replica
  realtime queues into subscriptions with `AutoDeleteOnIdle`,
- dead-lettering comes built in,
- auth via managed identity instead of a password,
- optionally scaling the worker with the KEDA `azure-servicebus` scaler.

Topics need the Standard tier, which has a small fixed monthly fee.

**Redis.** Azure Managed Redis (successor of Azure Cache for Redis) bills hourly even on the smallest tier.
A `redis:8.10-alpine` container on Consumption only costs its vCPU and memory seconds. The app uses Redis
purely as a cache. The health check reports Degraded, not Unhealthy, and HybridCache falls back to the
database, so losing it is harmless.

**Mailpit.** The app speaks unauthenticated SMTP and Azure blocks outbound port 25 on most subscription
types. An internal SMTP sink is the honest option for a demo.

**Trade-off.** None of these containers has persistent storage. If RabbitMQ restarts, messages still in its
queues are lost, and the outbox won't re-send them because it already marked them sent after the publisher
confirm. An Azure Files volume would fix that for a small cost and slower I/O. Refresh tokens live in
PostgreSQL, so they're not affected.

## What would change for production

- Managed messaging and cache (Service Bus Standard/Premium, Azure Managed Redis) with managed identity
  (Entra ID) auth instead of passwords.
- Private networking: a VNet-integrated environment, PostgreSQL with VNet integration or a private endpoint
  and no public access, Key Vault and registry behind private endpoints, a WAF in front (Front Door or
  Application Gateway).
- Zone redundancy: zone-redundant environment, PostgreSQL General Purpose with zone-redundant HA and
  geo-redundant backups, min 2 replicas for api, web and worker.
- Entra ID auth for PostgreSQL via the managed identity instead of a password in the connection string.
- Images copied to Azure Container Registry (pulled with managed identity), with signing and vulnerability scanning.
- Application Insights through the managed OpenTelemetry agent, alerts on health, error rates and
  dead-letter queues, longer log retention.
- Multiple-revision mode with traffic splitting (blue/green), and a separate subscription per environment.

## Known caveats

- First deployment: RBAC propagation for the managed identities can lag a few minutes. If a container app
  can't resolve a Key Vault secret, run the workflow again.
- Client IP behind several proxies: browser -> Container Apps ingress -> web (nginx) -> Container Apps ingress -> api
  means `X-Forwarded-For` has more than one hop. With the default `forwardLimit = 1` the API takes the right-most
  entry, which may be a proxy, so every user would share one rate-limit bucket. After the first deployment check
  the client IP the API logs and set `forwardLimit` to the real number of hops - not more, or a client could put a
  fake IP into the header and dodge the per-IP limits.
- Demo accounts: `seedDemoData` is off by default. When on, it seeds the events and the demo customer; the admin and
  gate staff accounts only with `SEED_ADMIN_PASSWORD` / `SEED_STAFF_PASSWORD` (12+ chars, environment secrets). The
  passwords in the main README are for local Development only and never reach a deployment.
- Docker Hub limits: `rabbitmq`, `redis` and `mailpit` come from Docker Hub, which rate-limits anonymous
  pulls. Mirror them to GHCR or ACR if it becomes a problem.
- Budget start date: a new budget starts on the first day of the current month. On later runs the workflow
  reads the existing budget's start date and passes it back (`BUDGET_START_DATE`), so a redeploy next month
  doesn't try to move it. Deploying by hand, set that variable yourself or use `deployBudget = false`.
