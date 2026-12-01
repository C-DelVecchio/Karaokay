// Karaokay — Azure $0/month public demo (Slice 6a).
//
// One resource group holds every piece of the public portfolio demo:
//   * Static Web Apps (Free)      — the React/Vite bundle and the static demo tracks.
//   * Container Apps (Consumption) — the API, single replica, scale-to-zero, sticky sessions.
//   * Azure SQL Database (free offer) — GP_S_Gen5_2 serverless, auto-pause after 15 min idle.
//   * Log Analytics (PerGB2018)    — 5 GB/month free grant, hard-capped at ~0.16 GB/day.
//
// Deploy with .github/workflows/deploy-demo.yml, or by hand:
//   az deployment group create -g <rg> -f infra/azure/main.bicep \
//     -p sqlAdminLogin=<login> sqlAdminPassword=<password> apiImage=<ghcr-image>
//
// Every SKU below is chosen to stay inside a permanent free allowance (constraint C1). Free-tier
// caveats are documented next to each resource so a future edit cannot silently start billing.

targetScope = 'resourceGroup'

@description('Region where all four free SKUs exist (Static Web Apps, Container Apps, Azure SQL free offer, Log Analytics).')
param location string = 'westeurope'

// The longest name is `${namePrefix}-api-${nameSuffix}`: 14 + 5 + 13 = 32 chars, the Container App
// limit. The suffix always follows `-api-`, so a trailing hyphen on the prefix cannot end the name.
@description('Lowercase prefix for every resource name. Keep it short; the suffix is appended.')
@minLength(3)
@maxLength(14)
@pattern('^[a-z][a-z0-9-]*[a-z0-9]$')
param namePrefix string = 'karaokay'

@description('Name suffix shared by all resources. Defaults to a stable per-subscription/resource-group hash, which also makes the globally unique SQL server name collision-resistant.')
param nameSuffix string = uniqueString(subscription().subscriptionId, resourceGroup().name)

@description('Azure SQL administrator login. Also used in the Container App connection string.')
param sqlAdminLogin string

@description('Azure SQL administrator password. Avoid semicolons and braces: it is interpolated into a connection string.')
@secure()
param sqlAdminPassword string

// The first deploy-demo.yml run publishes the GHCR package as PRIVATE by default (repository
// packages inherit the repository visibility only when the repository itself is public). A
// Container App cannot pull a private package anonymously: the revision would fail to start and
// the workflow used to report success anyway. Either make the package public (GitHub → Packages →
// the package → Package settings → Change visibility → Public), or wire a PAT into
// `configuration.registries` + `secrets` below (the documented alternative; see the workflow
// header's GHCR_PAT note).
@description('Full image reference pushed by the deploy workflow, e.g. ghcr.io/<owner>/<repo>/api:latest. The GHCR package must be public (default: make it public after the first push) or the Container App needs registry credentials.')
param apiImage string

var sqlServerName = '${namePrefix}-${nameSuffix}'
var databaseName = 'karaokay'
var logAnalyticsName = '${namePrefix}-logs-${nameSuffix}'
var environmentName = '${namePrefix}-env-${nameSuffix}'
var apiName = '${namePrefix}-api-${nameSuffix}'
var swaName = '${namePrefix}-web-${nameSuffix}'

// ---------------------------------------------------------------------------------------------
// Log Analytics — PerGB2018 is pay-as-you-go with a 5 GB per billing account per MONTH free
// grant (not per day). workspaceCapping.dailyQuotaGb is a hard daily stop; 0.16 GB/day × ~31 days
// ≈ 4.96 GB/month, so the cap proves the $0 claim instead of merely alerting on it. Retention
// 30 days is included in the plan.
// ---------------------------------------------------------------------------------------------
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: 0.16
    }
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

// ---------------------------------------------------------------------------------------------
// Azure SQL — the free offer allows up to ten free-tier serverless General Purpose databases per
// subscription (the first one fixes the region for the rest): GP_S_Gen5_2 (2 vCores), 100,000
// vCore-seconds/month, 32 GB data + 32 GB backup, auto-pause after 15 minutes of inactivity.
// useFreeLimit + AutoPause make exhaustion pause the database until the next calendar month
// instead of billing overages. Requested backup redundancy Local is the free choice.
// ---------------------------------------------------------------------------------------------
resource sqlServer 'Microsoft.Sql/servers@2023-08-01' = {
  name: sqlServerName
  location: location
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

// 0.0.0.0-0.0.0.0 is the special "Allow Azure services" range. It is what lets the Container App
// (and the GitHub-hosted deploy/verification steps, when run inside Azure) reach the server; no
// developer workstation IP is opened by this template.
resource sqlFirewallAllowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sqlServer
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource sqlDatabase 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sqlServer
  name: databaseName
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    maxSizeBytes: 34359738368
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
  }
  dependsOn: [
    sqlFirewallAllowAzure
  ]
}

// ---------------------------------------------------------------------------------------------
// Container Apps — Consumption plan. minReplicas 0 gives scale-to-zero; maxReplicas 1 keeps the
// in-memory RoomRegistry/PlaybackAuthority correct without a SignalR backplane (ADR-001).
// Sticky ingress sessions are required because SignalR WebSockets must stay on the one replica.
// ---------------------------------------------------------------------------------------------
resource containerEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
  }
}

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: apiName
  location: location
  properties: {
    environmentId: containerEnvironment.id
    configuration: {
      // Single revision mode is required for sticky sessions; a revision swap is atomic.
      activeRevisionsMode: 'Single'
      // The SQL password must never appear in revision metadata (`az containerapp show`). The
      // whole connection string is a Container App secret and the env below references it.
      secrets: [
        {
          name: 'karaokay-connection-string'
          value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Initial Catalog=${databaseName};Persist Security Info=False;User ID=${sqlAdminLogin};Password=${sqlAdminPassword};MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
        }
      ]
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto' // WebSockets when available, HTTP fallback.
        allowInsecure: false
        stickySessions: {
          affinity: 'sticky'
        }
      }
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'cloud'
            }
            {
              name: 'ASPNETCORE_URLS'
              value: 'http://+:8080'
            }
            {
              // ACA ingress is the only path to the container, and it appends the real client IP
              // to X-Forwarded-For. This switches on the hosting-level forwarded-headers
              // middleware (documented ACA pattern: cleared KnownProxies/KnownNetworks, default
              // ForwardLimit=1), so the per-IP room limiter partitions on the rightmost entry;
              // a client-supplied spoofed prefix is never consumed. The app's own explicit
              // ForwardedHeaders:KnownProxies path stays dormant here because that list is unset
              // in this deployment, so the two never double-apply. Contrast ADR-009's
              // explicit-proxy trust list for self-host.
              name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
              value: 'true'
            }
            {
              // The cloud profile fails fast without this value (Program.cs). The full string is
              // a Container App secret (see configuration.secrets); Encrypt=true is required by
              // Azure SQL and TrustServerCertificate stays false.
              name: 'ConnectionStrings__Karaokay'
              secretRef: 'karaokay-connection-string'
            }
            {
              name: 'Database__Provider'
              value: 'sqlserver'
            }
            {
              // QR join URLs must point at the web origin, never at the API ingress.
              name: 'PublicBaseUrl'
              value: 'https://${staticWebApp.properties.defaultHostname}'
            }
            {
              name: 'Cors__AllowedOrigins__0'
              value: 'https://${staticWebApp.properties.defaultHostname}'
            }
            {
              // Configuration arrays merge by index, so index 1 of appsettings.cloud.json's
              // (127.0.0.1:5173) is overridden here with the SWA origin. The resulting allow-list
              // is SWA-only; the harmless duplicate at index 0/1 removes every loopback origin
              // from production.
              name: 'Cors__AllowedOrigins__1'
              value: 'https://${staticWebApp.properties.defaultHostname}'
            }
          ]
          probes: [
            {
              // Startup is not DB-coupled by design (the server has no database health check), but
              // the process does not listen until migrations, demo seeding, and room rehydration
              // finish. A cold boot can legitimately take ~90 s, so the startup budget is
              // 10 s + (10 × 30 s) = 310 s. /healthz only reports process health.
              type: 'Startup'
              httpGet: {
                path: '/healthz'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 30
              failureThreshold: 10
              timeoutSeconds: 5
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/healthz'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 1
              periodSeconds: 30
              failureThreshold: 3
              timeoutSeconds: 5
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
  dependsOn: [
    sqlDatabase
  ]
}

// ---------------------------------------------------------------------------------------------
// Static Web Apps — Free tier, no repository binding. The deploy workflow builds the SPA with
// VITE_API_BASE_URL pointing at the Container App and uploads src/clients/web/dist with the SWA
// deployment token. staticwebapp.config.json (routes/cache/mime types) travels in dist.
// ---------------------------------------------------------------------------------------------
resource staticWebApp 'Microsoft.Web/staticSites@2023-12-01' = {
  name: swaName
  location: location
  sku: {
    name: 'Free'
    tier: 'Free'
  }
  properties: {
    allowConfigFileUpdates: true
  }
}

@description('Public API origin (Container App ingress FQDN). The SPA receives this as VITE_API_BASE_URL.')
output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'

@description('Public web origin (Static Web Apps default hostname). This is the live demo URL and PublicBaseUrl.')
output swaUrl string = 'https://${staticWebApp.properties.defaultHostname}'

@description('Container App resource name, useful for log/status commands.')
output apiName string = api.name

@description('Static Web App resource name; the workflow uses it to fetch the deployment token.')
output swaName string = staticWebApp.name

@description('Azure SQL logical server name.')
output sqlServerName string = sqlServer.name

@description('Azure SQL database name.')
output sqlDatabaseName string = sqlDatabase.name
