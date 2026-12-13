// TicketFlow on Azure Container Apps - resource-group scope.
// Cost-first demo topology: see deploy/azure/README.md for the architecture, costs and teardown.
targetScope = 'resourceGroup'

// ---------------------------------------------------------------------------------------------------------------
// General
// ---------------------------------------------------------------------------------------------------------------

@description('Azure region. Defaults to the resource group location.')
param location string = resourceGroup().location

@description('Short name prefix for all resources (letters/digits, starts with a letter).')
@minLength(2)
@maxLength(8)
param prefix string = 'tf'

@description('Environment name, part of resource names and tags (e.g. demo, staging).')
@minLength(2)
@maxLength(8)
param environmentName string = 'demo'

@description('Extra tags merged into the default tags on every resource.')
param tags object = {}

// ---------------------------------------------------------------------------------------------------------------
// Images (pushed to GHCR by CI)
// ---------------------------------------------------------------------------------------------------------------

param apiImage string = 'ghcr.io/kamil34/ticketflow/api:latest'
param workerImage string = 'ghcr.io/kamil34/ticketflow/worker:latest'
param webImage string = 'ghcr.io/kamil34/ticketflow/web:latest'

@description('Image used by the migration job (the API image of the release being rolled out).')
param migrationImage string = apiImage

param rabbitMqImage string = 'docker.io/library/rabbitmq:4-alpine'
param redisImage string = 'docker.io/library/redis:8.10-alpine'
param mailpitImage string = 'docker.io/axllent/mailpit:v1.33'

@description('Registry server for the TicketFlow images.')
param registryServer string = 'ghcr.io'

@description('Registry user name. Leave empty when the GHCR packages are public (no credentials needed).')
param registryUsername string = ''

@description('Registry password / GitHub PAT with read:packages. Only used when registryUsername is set.')
@secure()
param registryPassword string = ''

// ---------------------------------------------------------------------------------------------------------------
// Secrets (never committed: main.bicepparam reads them from environment variables)
// ---------------------------------------------------------------------------------------------------------------

param postgresAdminLogin string = 'ticketflow'

@secure()
@minLength(12)
param postgresAdminPassword string

@description('Password of ticketflow_app, the account of the API and the worker (rows only, no schema changes). Printable ASCII without spaces, quotes or semicolons: it goes into a connection string.')
@secure()
@minLength(12)
param postgresAppPassword string

@description('HMAC key for JWTs, at least 32 characters.')
@secure()
@minLength(32)
param jwtSigningKey string

@description('HMAC key for ticket QR codes (Tickets__SigningKey), at least 32 characters, different from the JWT key.')
@secure()
@minLength(32)
param ticketsSigningKey string

param rabbitMqUserName string = 'ticketflow'

@secure()
@minLength(12)
param rabbitMqPassword string

@description('Password for the optional Redis container (required when deployRedis is true).')
@secure()
param redisPassword string = ''

@description('Simulated: "Pay" confirms directly (no keys). Stripe: Stripe Checkout, use test mode keys for a demo.')
@allowed(['Simulated', 'Stripe'])
param paymentProvider string = 'Simulated'

@description('Stripe secret key (sk_test_...). API and worker. Only used when paymentProvider is Stripe.')
@secure()
param stripeSecretKey string = ''

@description('Signing secret (whsec_...) of the Stripe webhook endpoint. API only. Only used when paymentProvider is Stripe.')
@secure()
param stripeWebhookSecret string = ''

// ---------------------------------------------------------------------------------------------------------------
// Sizing & behaviour
// ---------------------------------------------------------------------------------------------------------------

@description('Npgsql pool size per process. B1ms allows ~50 connections: (api max replicas + worker replicas) x pool + migration job must stay below it.')
param postgresMaxPoolSize int = 10

@description('1 keeps SignalR connections and the realtime RabbitMQ consumer warm; 0 is cheaper but the first request after idle waits for a cold start.')
@minValue(0)
param apiMinReplicas int = 1

@maxValue(4)
param apiMaxReplicas int = 2

@description('nginx starts in about a second, so the SPA front end may scale to zero.')
@minValue(0)
param webMinReplicas int = 0

@description('The worker polls the outbox and consumes queues - it must always run (no HTTP traffic could wake it up).')
@minValue(1)
param workerReplicas int = 1

@description('Seed demo events and the demo customer when the migration job runs. Admin and staff accounts are created only with seedAdminPassword / seedStaffPassword - the demo passwords in the README never reach a deployment.')
param seedDemoData bool = false

@description('Password of the seeded admin account (12+ chars). Empty = no admin account is seeded.')
@secure()
param seedAdminPassword string = ''

@description('Password of the seeded gate staff account (12+ chars). Empty = no staff account is seeded.')
@secure()
param seedStaffPassword string = ''

@description('Deploy a Redis container app (internal TCP 6379) as the shared HybridCache L2 and pass ConnectionStrings__Redis to the API. Without it each API replica caches in memory only.')
param deployRedis bool = false

@description('Deploy Mailpit as an internal SMTP sink (the worker sends ticket e-mails via unauthenticated SMTP).')
param deployMailpit bool = true

@description('External SMTP relay host when deployMailpit is false (must accept unauthenticated SMTP from the app).')
param smtpHost string = ''
param smtpPort int = 25

@description('Optional OTLP endpoint (e.g. an OpenTelemetry Collector forwarding to Application Insights). Empty = tracing export off.')
param otlpEndpoint string = ''

@description('Proxies in front of the API whose X-Forwarded-For entries are trusted (ForwardedHeaders:ForwardLimit). Check the client IP the API logs after the first deployment and set the real hop count - never more.')
@minValue(1)
@maxValue(5)
param forwardLimit int = 1

@description('Log Analytics daily ingestion cap in GB.')
param logDailyCapGb string = '0.5'

// ---------------------------------------------------------------------------------------------------------------
// Budget
// ---------------------------------------------------------------------------------------------------------------

@description('Create a monthly Cost Management budget on the resource group (needs a supported offer type and rights).')
param deployBudget bool = true

@description('Monthly budget amount in the subscription billing currency.')
param budgetAmount int = 5

@description('E-mail for budget alerts. Budget is skipped when empty.')
param budgetAlertEmail string = ''

@description('Budget start date (yyyy-MM-dd). Empty = first day of the current month. A budget keeps its start date, so the deploy workflow passes the existing one on later runs.')
param budgetStartDate string = ''

@description('Do not set: evaluated at deployment time, used when budgetStartDate is empty.')
param currentMonthStart string = utcNow('yyyy-MM-01')

// ---------------------------------------------------------------------------------------------------------------
// Naming & shared values
// ---------------------------------------------------------------------------------------------------------------

var baseName = toLower('${prefix}-${environmentName}')
var suffix = take(uniqueString(resourceGroup().id, baseName), 6)
var commonTags = union({ application: 'ticketflow', environment: environmentName, managedBy: 'bicep' }, tags)

var names = {
  logAnalytics: '${baseName}-log'
  environment: '${baseName}-cae'
  keyVault: '${replace(baseName, '-', '')}kv${suffix}' // globally unique, <= 24 chars
  postgres: '${baseName}-pg-${suffix}' // globally unique
  api: '${baseName}-api'
  worker: '${baseName}-worker'
  web: '${baseName}-web'
  rabbitmq: '${baseName}-rabbitmq'
  redis: '${baseName}-redis'
  mailpit: '${baseName}-mailpit'
  migrationJob: '${baseName}-migrate'
  budget: '${baseName}-budget'
}

var useRegistryCredentials = !empty(registryUsername)
var useStripe = paymentProvider == 'Stripe'

// ---------------------------------------------------------------------------------------------------------------
// Platform
// ---------------------------------------------------------------------------------------------------------------

module platform 'modules/environment.bicep' = {
  name: 'platform'
  params: {
    location: location
    tags: commonTags
    logAnalyticsName: names.logAnalytics
    environmentName: names.environment
    logDailyCapGb: logDailyCapGb
  }
}

module postgres 'modules/postgres.bicep' = {
  name: 'postgres'
  params: {
    location: location
    tags: commonTags
    serverName: names.postgres
    administratorLogin: postgresAdminLogin
    administratorPassword: postgresAdminPassword
  }
}

var postgresAppLogin = 'ticketflow_app' // created by the migration job
var postgresServer = 'Host=${postgres.outputs.fqdn};Port=5432;Database=${postgres.outputs.databaseName};Ssl Mode=Require;Maximum Pool Size=${postgresMaxPoolSize}'
var postgresConnectionString = '${postgresServer};Username=${postgresAppLogin};Password=${postgresAppPassword}'
var postgresOwnerConnectionString = '${postgresServer};Username=${postgresAdminLogin};Password=${postgresAdminPassword}'

module keyVault 'modules/keyVault.bicep' = {
  name: 'keyVault'
  params: {
    location: location
    tags: commonTags
    keyVaultName: names.keyVault
    secrets: union(
      {
        'postgres-admin-password': postgresAdminPassword
        'postgres-app-password': postgresAppPassword
        'postgres-connection-string': postgresConnectionString
        'postgres-owner-connection-string': postgresOwnerConnectionString
        'jwt-signing-key': jwtSigningKey
        'tickets-signing-key': ticketsSigningKey
        'rabbitmq-password': rabbitMqPassword
      },
      deployRedis
        ? {
            'redis-password': redisPassword
            'redis-connection-string': '${names.redis}:6379,password=${redisPassword},abortConnect=false'
          }
        : {},
      useRegistryCredentials ? { 'registry-password': registryPassword } : {},
      useStripe ? { 'stripe-secret-key': stripeSecretKey, 'stripe-webhook-secret': stripeWebhookSecret } : {},
      empty(seedAdminPassword) ? {} : { 'seed-admin-password': seedAdminPassword },
      empty(seedStaffPassword) ? {} : { 'seed-staff-password': seedStaffPassword }
    )
  }
}

// Container app secret -> Key Vault secret (versionless URI = latest version).
var vaultUri = 'https://${names.keyVault}${environment().suffixes.keyvaultDns}/' // known up front, so what-if stays precise
var kvRef = {
  postgres: { name: 'postgres-connection-string', keyVaultUrl: '${vaultUri}secrets/postgres-connection-string' }
  postgresOwner: { name: 'postgres-owner-connection-string', keyVaultUrl: '${vaultUri}secrets/postgres-owner-connection-string' }
  postgresAppPassword: { name: 'postgres-app-password', keyVaultUrl: '${vaultUri}secrets/postgres-app-password' }
  jwt: { name: 'jwt-signing-key', keyVaultUrl: '${vaultUri}secrets/jwt-signing-key' }
  tickets: { name: 'tickets-signing-key', keyVaultUrl: '${vaultUri}secrets/tickets-signing-key' }
  rabbitmq: { name: 'rabbitmq-password', keyVaultUrl: '${vaultUri}secrets/rabbitmq-password' }
  redisPassword: { name: 'redis-password', keyVaultUrl: '${vaultUri}secrets/redis-password' }
  redisConnection: { name: 'redis-connection-string', keyVaultUrl: '${vaultUri}secrets/redis-connection-string' }
  registry: { name: 'registry-password', keyVaultUrl: '${vaultUri}secrets/registry-password' }
  stripeKey: { name: 'stripe-secret-key', keyVaultUrl: '${vaultUri}secrets/stripe-secret-key' }
  stripeWebhook: { name: 'stripe-webhook-secret', keyVaultUrl: '${vaultUri}secrets/stripe-webhook-secret' }
  seedAdmin: { name: 'seed-admin-password', keyVaultUrl: '${vaultUri}secrets/seed-admin-password' }
  seedStaff: { name: 'seed-staff-password', keyVaultUrl: '${vaultUri}secrets/seed-staff-password' }
}

// Only the migration job seeds, so only it gets these.
var seedSecrets = concat(empty(seedAdminPassword) ? [] : [kvRef.seedAdmin], empty(seedStaffPassword) ? [] : [kvRef.seedStaff])
var seedEnv = concat(
  empty(seedAdminPassword) ? [] : [{ name: 'Seed__AdminPassword', secretRef: kvRef.seedAdmin.name }],
  empty(seedStaffPassword) ? [] : [{ name: 'Seed__StaffPassword', secretRef: kvRef.seedStaff.name }]
)

var registrySecrets = useRegistryCredentials ? [kvRef.registry] : []
var registries = useRegistryCredentials
  ? [{ server: registryServer, username: registryUsername, passwordSecretRef: 'registry-password' }]
  : []

// ---------------------------------------------------------------------------------------------------------------
// Supporting services as containers (no managed RabbitMQ in Azure; Redis/Mailpit as containers to stay cheap)
// ---------------------------------------------------------------------------------------------------------------

var rabbitmqSecrets = [kvRef.rabbitmq]

module rabbitmqIdentity 'modules/appIdentity.bicep' = {
  name: 'rabbitmqIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.rabbitmq}-id'
    vaultName: names.keyVault
    secretNames: map(rabbitmqSecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module rabbitmq 'modules/containerApp.bicep' = {
  name: 'rabbitmq'
  params: {
    name: names.rabbitmq
    location: location
    tags: union(commonTags, { component: 'rabbitmq' })
    environmentId: platform.outputs.environmentId
    identityId: rabbitmqIdentity.outputs.identityId
    image: rabbitMqImage
    cpu: '0.5'
    memory: '1Gi'
    keyVaultSecrets: rabbitmqSecrets
    env: [
      { name: 'RABBITMQ_DEFAULT_USER', value: rabbitMqUserName }
      { name: 'RABBITMQ_DEFAULT_PASS', secretRef: kvRef.rabbitmq.name }
    ]
    // Internal TCP ingress: reachable only inside the environment as <app name>:5672.
    ingress: { external: false, transport: 'tcp', targetPort: 5672, exposedPort: 5672 }
    probes: [
      { type: 'Startup', tcpSocket: { port: 5672 }, initialDelaySeconds: 5, periodSeconds: 5, failureThreshold: 30 }
      { type: 'Liveness', tcpSocket: { port: 5672 }, periodSeconds: 20 }
    ]
    minReplicas: 1
    maxReplicas: 1 // single broker node, state is not shared between replicas
  }
}

var redisSecrets = [kvRef.redisPassword]

module redisIdentity 'modules/appIdentity.bicep' = if (deployRedis) {
  name: 'redisIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.redis}-id'
    vaultName: names.keyVault
    secretNames: map(redisSecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module redis 'modules/containerApp.bicep' = if (deployRedis) {
  name: 'redis'
  params: {
    name: names.redis
    location: location
    tags: union(commonTags, { component: 'redis' })
    environmentId: platform.outputs.environmentId
    identityId: redisIdentity!.outputs.identityId
    image: redisImage
    keyVaultSecrets: redisSecrets
    env: [{ name: 'REDIS_PASSWORD', secretRef: kvRef.redisPassword.name }]
    // Cache only (same flags as docker-compose): no persistence, bounded memory, LRU eviction.
    command: [
      '/bin/sh'
      '-c'
      'exec redis-server --save "" --appendonly no --maxmemory 128mb --maxmemory-policy allkeys-lru --requirepass "$REDIS_PASSWORD"'
    ]
    ingress: { external: false, transport: 'tcp', targetPort: 6379, exposedPort: 6379 }
    minReplicas: 1
    maxReplicas: 1
  }
}

module mailpit 'modules/containerApp.bicep' = if (deployMailpit) {
  name: 'mailpit'
  params: {
    name: names.mailpit
    location: location
    tags: union(commonTags, { component: 'mailpit' })
    environmentId: platform.outputs.environmentId
    image: mailpitImage
    ingress: { external: false, transport: 'tcp', targetPort: 1025, exposedPort: 1025 }
    minReplicas: 1
    maxReplicas: 1
  }
}

// ---------------------------------------------------------------------------------------------------------------
// TicketFlow services
// ---------------------------------------------------------------------------------------------------------------

// Container Apps FQDN = <app name>.<environment default domain>. Computed instead of taken from the web module,
// because the web app already depends on the API (its nginx proxies to the API FQDN) - that would be a cycle.
var webUrl = 'https://${names.web}.${platform.outputs.defaultDomain}'

var paymentsEnv = [{ name: 'Payments__Provider', value: paymentProvider }]
var stripeKeyEnv = useStripe ? [{ name: 'Payments__Stripe__SecretKey', secretRef: kvRef.stripeKey.name }] : []

var otelEnv = empty(otlpEndpoint) ? [] : [{ name: 'OTEL_EXPORTER_OTLP_ENDPOINT', value: otlpEndpoint }]

var brokerEnv = [
  { name: 'RabbitMq__HostName', value: names.rabbitmq }
  { name: 'RabbitMq__Port', value: '5672' }
  { name: 'RabbitMq__UserName', value: rabbitMqUserName }
  { name: 'RabbitMq__Password', secretRef: kvRef.rabbitmq.name }
]

var dotnetEnv = concat([{ name: 'ConnectionStrings__Postgres', secretRef: kvRef.postgres.name }], brokerEnv, otelEnv)

var apiEnv = concat(
  dotnetEnv,
  [
    { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
    { name: 'Jwt__SigningKey', secretRef: kvRef.jwt.name }
    { name: 'Tickets__SigningKey', secretRef: kvRef.tickets.name } // API only - the worker never gets it
    { name: 'Database__MigrateOnStartup', value: 'false' } // the migration job owns schema changes
    { name: 'ForwardedHeaders__ForwardLimit', value: string(forwardLimit) }
    { name: 'OTEL_SERVICE_NAME', value: 'ticketflow-api' }
  ],
  deployRedis ? [{ name: 'ConnectionStrings__Redis', secretRef: kvRef.redisConnection.name }] : [],
  paymentsEnv,
  [{ name: 'Payments__PublicWebUrl', value: webUrl }], // where Stripe sends the user back after the checkout
  stripeKeyEnv,
  useStripe ? [{ name: 'Payments__Stripe__WebhookSecret', secretRef: kvRef.stripeWebhook.name }] : []
)

var apiSecrets = concat(
  [kvRef.postgres, kvRef.rabbitmq, kvRef.jwt, kvRef.tickets],
  deployRedis ? [kvRef.redisConnection] : [],
  registrySecrets,
  useStripe ? [kvRef.stripeKey, kvRef.stripeWebhook] : []
)

module apiIdentity 'modules/appIdentity.bicep' = {
  name: 'apiIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.api}-id'
    vaultName: names.keyVault
    secretNames: map(apiSecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module api 'modules/containerApp.bicep' = {
  name: 'api'
  params: {
    name: names.api
    location: location
    tags: union(commonTags, { component: 'api' })
    environmentId: platform.outputs.environmentId
    identityId: apiIdentity.outputs.identityId
    image: apiImage
    cpu: '0.5'
    memory: '1Gi'
    registries: registries
    keyVaultSecrets: apiSecrets
    env: apiEnv
    // HTTP ingress handles the WebSocket upgrade for SignalR (/hubs). The SPA uses skipNegotiation + WebSockets,
    // so no sticky sessions are needed; each replica consumes its own RabbitMQ queue for realtime fan-out.
    ingress: { external: true, transport: 'auto', targetPort: 8080, allowInsecure: false }
    probes: [
      { type: 'Startup', httpGet: { path: '/health/live', port: 8080 }, initialDelaySeconds: 2, periodSeconds: 3, failureThreshold: 30 }
      { type: 'Liveness', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 10 }
      { type: 'Readiness', httpGet: { path: '/health/ready', port: 8080 }, periodSeconds: 10, failureThreshold: 3 }
    ]
    minReplicas: apiMinReplicas
    maxReplicas: apiMaxReplicas
    scaleRules: [{ name: 'http', http: { metadata: { concurrentRequests: '50' } } }]
  }
  dependsOn: [rabbitmq, redis]
}

var workerSecrets = concat([kvRef.postgres, kvRef.rabbitmq], registrySecrets, useStripe ? [kvRef.stripeKey] : [])

module workerIdentity 'modules/appIdentity.bicep' = {
  name: 'workerIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.worker}-id'
    vaultName: names.keyVault
    secretNames: map(workerSecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module worker 'modules/containerApp.bicep' = {
  name: 'worker'
  params: {
    name: names.worker
    location: location
    tags: union(commonTags, { component: 'worker' })
    environmentId: platform.outputs.environmentId
    identityId: workerIdentity.outputs.identityId
    image: workerImage
    cpu: '0.5'
    memory: '1Gi'
    registries: registries
    keyVaultSecrets: workerSecrets
    // The worker closes Stripe checkouts of released reservations, so it needs the API key (not the webhook secret).
    env: concat(dotnetEnv, [
      { name: 'DOTNET_ENVIRONMENT', value: 'Production' }
      { name: 'Smtp__Host', value: deployMailpit ? names.mailpit : smtpHost }
      { name: 'Smtp__Port', value: string(deployMailpit ? 1025 : smtpPort) }
      { name: 'App__PublicWebUrl', value: webUrl } // links in e-mails
      { name: 'OTEL_SERVICE_NAME', value: 'ticketflow-worker' }
    ], paymentsEnv, stripeKeyEnv)
    ingress: null // background service, no HTTP endpoint
    minReplicas: workerReplicas
    maxReplicas: workerReplicas
  }
  dependsOn: [rabbitmq, mailpit]
}

module webIdentity 'modules/appIdentity.bicep' = {
  name: 'webIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.web}-id'
    vaultName: names.keyVault
    secretNames: map(registrySecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module web 'modules/containerApp.bicep' = {
  name: 'web'
  params: {
    name: names.web
    location: location
    tags: union(commonTags, { component: 'web' })
    environmentId: platform.outputs.environmentId
    identityId: webIdentity.outputs.identityId
    image: webImage
    registries: registries
    keyVaultSecrets: registrySecrets
    // nginx proxies /api and /hubs to the API app (rendered from web/nginx.conf.template).
    env: [{ name: 'API_UPSTREAM', value: 'https://${api.outputs.fqdn}' }]
    ingress: { external: true, transport: 'auto', targetPort: 8080, allowInsecure: false }
    probes: [
      { type: 'Readiness', httpGet: { path: '/', port: 8080 }, periodSeconds: 10 }
    ]
    minReplicas: webMinReplicas
    maxReplicas: 2
    scaleRules: [{ name: 'http', http: { metadata: { concurrentRequests: '100' } } }]
  }
}

// The only place with the owner's connection string.
var migrationJobSecrets = concat(
  [kvRef.postgresOwner, kvRef.postgresAppPassword, kvRef.rabbitmq, kvRef.jwt, kvRef.tickets],
  registrySecrets,
  seedSecrets
)

module migrationJobIdentity 'modules/appIdentity.bicep' = {
  name: 'migrationJobIdentity'
  params: {
    location: location
    tags: commonTags
    name: '${names.migrationJob}-id'
    vaultName: names.keyVault
    secretNames: map(migrationJobSecrets, secret => secret.name)
  }
  dependsOn: [keyVault] // the secrets must exist
}

module migrationJob 'modules/migrationJob.bicep' = {
  name: 'migrationJob'
  params: {
    name: names.migrationJob
    location: location
    tags: union(commonTags, { component: 'migrate' })
    environmentId: platform.outputs.environmentId
    identityId: migrationJobIdentity.outputs.identityId
    image: migrationImage
    registries: registries
    keyVaultSecrets: migrationJobSecrets
    env: concat(brokerEnv, otelEnv, [
      { name: 'ConnectionStrings__Postgres', secretRef: kvRef.postgresOwner.name }
      { name: 'Database__AppUser__Name', value: postgresAppLogin }
      { name: 'Database__AppUser__Password', secretRef: kvRef.postgresAppPassword.name }
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      // Same host as the API, whose options are validated on start-up.
      { name: 'Jwt__SigningKey', secretRef: kvRef.jwt.name }
      { name: 'Tickets__SigningKey', secretRef: kvRef.tickets.name }
      { name: 'Database__MigrateOnStartup', value: 'true' }
      { name: 'Database__Seed', value: string(seedDemoData) }
    ], seedEnv)
  }
}

module budget 'modules/budget.bicep' = if (deployBudget && !empty(budgetAlertEmail)) {
  name: 'budget'
  params: {
    name: names.budget
    amount: budgetAmount
    contactEmails: [budgetAlertEmail]
    startDate: empty(budgetStartDate) ? currentMonthStart : budgetStartDate
  }
}

// ---------------------------------------------------------------------------------------------------------------
// Outputs (consumed by .github/workflows/deploy-azure.yml)
// ---------------------------------------------------------------------------------------------------------------

output webUrl string = 'https://${web.outputs.fqdn}'
output apiUrl string = 'https://${api.outputs.fqdn}'
output apiAppName string = api.outputs.name
output workerAppName string = worker.outputs.name
output webAppName string = web.outputs.name
output migrationJobName string = migrationJob.outputs.name
output keyVaultName string = names.keyVault
output postgresServerName string = postgres.outputs.serverName
