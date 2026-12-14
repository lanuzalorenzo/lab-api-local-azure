targetScope = 'resourceGroup'

@description('Workload name used by every resource name: lower-case letters and digits, without separators.')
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

@description('VM size of the single system node pool. B2s is the cheapest general-purpose size used for the lab; nodes are billed as separate Virtual Machines.')
@minLength(1)
param nodeVmSize string = 'Standard_B2s'

@description('Number of nodes in the system node pool. The lab uses one node to keep the cost bounded.')
@minValue(1)
@maxValue(3)
param nodeCount int = 1

// Naming: same CAF convention as main.bicep. The Container Registry name
// cannot contain hyphens, so resourceName omits the separators for type 'cr'.
// This standalone template is the opt-in paid layer for AKS and ACR; it is
// never imported by main.bicep, so the zero-cost deployment keeps its default.
func resourceName(resourceType string, workloadName string, environmentName string, regionShort string, instanceSuffix string) string =>
  resourceType == 'cr'
    ? '${resourceType}${workloadName}${environmentName}${regionShort}${instanceSuffix}'
    : '${resourceType}-${workloadName}-${environmentName}-${regionShort}-${instanceSuffix}'

// CAF short code per region; this table is the only place the region becomes a name.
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
  acr: resourceName('cr', workloadName, environmentName, regionCode, instanceSuffix)
  aks: resourceName('aks', workloadName, environmentName, regionCode, instanceSuffix)
}

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: names.acr
  location: location
  sku: {
    name: 'Basic'
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    adminUserEnabled: false
    dataEndpointEnabled: false
    publicNetworkAccess: 'Enabled'
  }
  tags: {
    workload: workloadName
    environment: environmentName
    managedBy: 'bicep'
  }
}

resource aks 'Microsoft.ContainerService/managedClusters@2024-09-01' = {
  name: names.aks
  location: location
  sku: {
    name: 'Base'
    tier: 'Free'
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    dnsPrefix: names.aks
    enableRBAC: true
    oidcIssuerProfile: {
      enabled: true
    }
    securityProfile: {
      workloadIdentity: {
        enabled: true
      }
    }
    agentPoolProfiles: [
      {
        name: 'system'
        count: nodeCount
        mode: 'System'
        vmSize: nodeVmSize
        osType: 'Linux'
        type: 'VirtualMachineScaleSets'
        osDiskSizeGB: 32
        enableAutoScaling: false
      }
    ]
    networkProfile: {
      networkPlugin: 'kubenet'
      loadBalancerSku: 'standard'
      outboundType: 'loadBalancer'
    }
  }
  tags: {
    workload: workloadName
    environment: environmentName
    managedBy: 'bicep'
  }
}

output acrName string = acr.name
output acrLoginServer string = acr.properties.loginServer
output aksName string = aks.name
output aksResourceGroup string = resourceGroup().name
