// Example parameters for a cheap, on-demand demo environment.
// Secrets and image tags are read from environment variables, so nothing sensitive is committed.
// The deploy workflow (.github/workflows/deploy-azure.yml) sets them from GitHub environment secrets/inputs.
using 'main.bicep'

param prefix = 'tf'
param environmentName = readEnvironmentVariable('ENVIRONMENT_NAME', 'demo')
param tags = {
  owner: 'kamil34'
  costCenter: 'portfolio'
}

// Images - running app images and the migration image are set separately so migrations run before the rollout.
param apiImage = readEnvironmentVariable('API_IMAGE', 'ghcr.io/kamil34/ticketflow/api:latest')
param workerImage = readEnvironmentVariable('WORKER_IMAGE', 'ghcr.io/kamil34/ticketflow/worker:latest')
param webImage = readEnvironmentVariable('WEB_IMAGE', 'ghcr.io/kamil34/ticketflow/web:latest')
param migrationImage = readEnvironmentVariable('MIGRATION_IMAGE', 'ghcr.io/kamil34/ticketflow/api:latest')

// Public GHCR packages need no credentials. For private packages set GHCR_USERNAME + GHCR_TOKEN (read:packages).
param registryUsername = readEnvironmentVariable('GHCR_USERNAME', '')
param registryPassword = readEnvironmentVariable('GHCR_TOKEN', '')

// Secrets - no defaults on purpose: deployment fails fast if they are missing.
param postgresAdminPassword = readEnvironmentVariable('POSTGRES_ADMIN_PASSWORD')
param postgresAppPassword = readEnvironmentVariable('POSTGRES_APP_PASSWORD')
param jwtSigningKey = readEnvironmentVariable('JWT_SIGNING_KEY')
param ticketsSigningKey = readEnvironmentVariable('TICKETS_SIGNING_KEY')
param rabbitMqPassword = readEnvironmentVariable('RABBITMQ_PASSWORD')

// Payments: Simulated by default. Stripe needs PAYMENTS_PROVIDER=Stripe plus both secrets (test mode keys).
param paymentProvider = readEnvironmentVariable('PAYMENTS_PROVIDER', 'Simulated')
param stripeSecretKey = readEnvironmentVariable('STRIPE_SECRET_KEY', '')
param stripeWebhookSecret = readEnvironmentVariable('STRIPE_WEBHOOK_SECRET', '')

// Sizing: B1ms has ~50 connections -> (2 api + 1 worker) x 10 + migration job 10 = 40.
param postgresMaxPoolSize = 10
param apiMinReplicas = 1
param apiMaxReplicas = 2
param webMinReplicas = 0
param workerReplicas = 1
param seedDemoData = bool(readEnvironmentVariable('SEED_DEMO_DATA', 'false'))
// Admin / staff of a seeded demo: only with these (12+ chars, from GitHub environment secrets).
param seedAdminPassword = readEnvironmentVariable('SEED_ADMIN_PASSWORD', '')
param seedStaffPassword = readEnvironmentVariable('SEED_STAFF_PASSWORD', '')

// Optional components.
param deployRedis = bool(readEnvironmentVariable('DEPLOY_REDIS', 'false'))
param redisPassword = readEnvironmentVariable('REDIS_PASSWORD', '')
param deployMailpit = true
param otlpEndpoint = ''

// Cost guard (alerts only - it does not stop anything).
param deployBudget = true
param budgetAmount = 5
param budgetAlertEmail = readEnvironmentVariable('BUDGET_ALERT_EMAIL', '')
param budgetStartDate = readEnvironmentVariable('BUDGET_START_DATE', '') // set by the workflow when the budget exists
