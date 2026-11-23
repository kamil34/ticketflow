// Log Analytics workspace + Container Apps environment (Consumption workload profile only: no fixed base fee).

param location string
param tags object
param logAnalyticsName string
param environmentName string

@description('Log retention in days. 30 is the minimum for the PerGB2018 SKU and stays inside the free retention period.')
@minValue(30)
param logRetentionDays int = 30

@description('Daily ingestion cap in GB. Ingestion stops for the rest of the day once reached (cost guard for a demo).')
param logDailyCapGb string = '0.5'

resource workspace 'Microsoft.OperationalInsights/workspaces@2025-07-01' = {
  name: logAnalyticsName
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: logRetentionDays
    workspaceCapping: { dailyQuotaGb: json(logDailyCapGb) }
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: environmentName
  location: location
  tags: tags
  properties: {
    // Container logs (stdout/stderr) and system logs go to Log Analytics.
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: workspace.properties.customerId
        sharedKey: workspace.listKeys().primarySharedKey
      }
    }
    // Consumption profile only: pay per vCPU-second / GiB-second used, scale to zero possible.
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
    zoneRedundant: false
  }
}

output environmentId string = environment.id
output defaultDomain string = environment.properties.defaultDomain
output workspaceId string = workspace.id
