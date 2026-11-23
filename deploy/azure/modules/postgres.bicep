// Azure Database for PostgreSQL Flexible Server, the cheapest useful configuration.
//
// Networking: public access, firewall limited to "Allow Azure services" (0.0.0.0 rule) + TLS enforced.
// Why not VNet integration: it needs a VNet-injected Container Apps environment, a delegated subnet for
// PostgreSQL and a private DNS zone - more moving parts for a demo. The trade-off: the 0.0.0.0 rule admits
// connections from any Azure-hosted IP (also other tenants), so the strong password + TLS carry the security.
// For production use private networking (see README).

param location string
param tags object
param serverName string
param administratorLogin string

@secure()
param administratorPassword string

param databaseName string = 'ticketflow'
param postgresVersion string = '17'

@description('Burstable B1ms: 1 vCore, 2 GiB RAM. Note: max_connections defaults to 50 on this size - keep pool sizes low.')
param skuName string = 'Standard_B1ms'

@description('Smallest storage size (GiB).')
param storageSizeGB int = 32

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' = {
  name: serverName
  location: location
  tags: tags
  sku: {
    name: skuName
    tier: 'Burstable'
  }
  properties: {
    version: postgresVersion
    administratorLogin: administratorLogin
    administratorLoginPassword: administratorPassword
    authConfig: {
      passwordAuth: 'Enabled'
      activeDirectoryAuth: 'Disabled'
    }
    storage: {
      storageSizeGB: storageSizeGB
      autoGrow: 'Disabled'
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: { mode: 'Disabled' }
    network: { publicNetworkAccess: 'Enabled' }
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2025-08-01' = {
  parent: server
  name: databaseName
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
}

// Start and end 0.0.0.0 is Azure's special value for "allow public access from any Azure service".
resource allowAzureServices 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2025-08-01' = {
  parent: server
  name: 'AllowAllAzureServicesAndResourcesWithinAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

output fqdn string = server.properties.fullyQualifiedDomainName
output serverName string = server.name
output databaseName string = database.name
