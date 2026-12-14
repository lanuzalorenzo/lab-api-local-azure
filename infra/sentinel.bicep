targetScope = 'resourceGroup'

@description('Workload name used by every resource name: lower-case letters and digits, without separators; the Key Vault limit sets the seven-character cap shared with the main template.')
@minLength(3)
@maxLength(7)
param workload string = 'ecomlab'

@description('Environment segment of every resource name.')
@allowed([
  'dev'
  'test'
  'prod'
])
param environmentName string = 'dev'

@description('Azure region for the deployment.')
@allowed([
  'westeurope'
  'northeurope'
  'spaincentral'
  'eastus'
])
param location string = 'westeurope'

@description('Log Analytics workspace retention in days. Thirty days is the lab baseline; longer retention has a per-GB monthly cost.')
@minValue(30)
@maxValue(90)
param logRetentionDays int = 30

@description('Daily ingestion cap for the workspace in GB. When the cap is reached, ingestion stops until the next UTC day, which bounds the cost of the lab.')
@minValue(1)
@maxValue(10)
param dailyQuotaGb int = 1

// Naming: same CAF convention as main.bicep and apim.bicep. This standalone
// template is the explicit opt-in for the paid observability/SIEM layer; it is
// never imported by main.bicep, so the zero-cost deployment keeps its default
// gate.
func resourceName(resourceType string, workloadName string, environmentName string, regionShort string, instanceSuffix string) string =>
  '${resourceType}-${workloadName}-${environmentName}-${regionShort}-${instanceSuffix}'

var regionCodes = {
  westeurope: 'weu'
  northeurope: 'neu'
  spaincentral: 'esc'
  eastus: 'eus'
}

var workloadIsValid = workload == toLower(workload) && !contains(workload, '-') && !contains(workload, '_') && !contains(workload, ' ')
var workloadName = workloadIsValid ? workload : fail('workload must use lower-case letters and digits, without separators.')
var instanceSuffix = substring(uniqueString(resourceGroup().id), 0, 4)
var regionCode = regionCodes[?location] ?? fail('location is not in regionCodes.')

var names = {
  logAnalytics: resourceName('log', workloadName, environmentName, regionCode, instanceSuffix)
}

// Workspace for the lab: PerGB2018 pay-as-you-go, 30-day retention and a daily
// ingestion cap so a runaway diagnostic setting cannot bill without limit.
// Microsoft Sentinel onboarding is documented in docs/runbooks/sentinel.md:
// the onboardingStates resource name is fixed by the provider to 'default' and
// is created after the workspace from the portal or CLI.
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: names.logAnalytics
  location: location
  tags: {
    workload: workloadName
    environment: environmentName
    managedBy: 'bicep'
  }
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: logRetentionDays
    workspaceCapping: {
      dailyQuotaGb: dailyQuotaGb
    }
    features: {
      enableLogAccessUsingOnlyResourcePermissions: true
    }
  }
}

output logAnalyticsWorkspaceId string = logAnalytics.id
output logAnalyticsWorkspaceName string = logAnalytics.name
output logAnalyticsWorkspaceCustomerId string = logAnalytics.properties.customerId
output dailyQuotaGb int = dailyQuotaGb
output logRetentionDays int = logRetentionDays
