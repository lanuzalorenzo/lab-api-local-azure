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

@description('Microsoft Entra ID tenant ID used by the JWT validation policy.')
@minLength(1)
param tenantId string

@description('Application ID URI expected in the aud claim of the token, for example api://<client-id>.')
@minLength(1)
param apiAudience string

@description('Public HTTPS hostname of the API backend, without scheme or path, for example <app>.azurewebsites.net. API Management Consumption/Developer without VNet injection cannot reach a private endpoint.')
@minLength(1)
@maxLength(253)
param apiBackendHost string

@description('Publisher email required by API Management.')
@minLength(3)
@maxLength(100)
param publisherEmail string

@description('Publisher display name required by API Management.')
@minLength(1)
@maxLength(100)
param publisherName string = 'EcommerceApi lab'

// Naming: same CAF convention as main.bicep. This standalone template is the
// explicit opt-in for the paid API Management layer; it is never imported by
// main.bicep, so the zero-cost deployment keeps its default gate.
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

var backendHostIsValid = !contains(apiBackendHost, '://') && !contains(apiBackendHost, '/')
var backendHostName = backendHostIsValid ? apiBackendHost : fail('apiBackendHost must be a hostname without scheme or path.')

var names = {
  apim: resourceName('apim', workloadName, environmentName, regionCode, instanceSuffix)
  api: resourceName('api', workloadName, environmentName, regionCode, 'ecom')
  getProducts: resourceName('op', workloadName, environmentName, regionCode, 'products')
  getOrders: resourceName('op', workloadName, environmentName, regionCode, 'orders')
  createOrder: resourceName('op', workloadName, environmentName, regionCode, 'order')
}

var authority = '${environment().authentication.loginEndpoint}${tenantId}/v2.0'
var apiPolicy = format('''
<policies>
  <inbound>
    <base />
    <!-- El límite va antes del JWT para cortar también el tráfico sin autenticar. -->
    <rate-limit-by-key calls="120" renewal-period="60" counter-key="@(context.Request.IpAddress)" />
    <validate-jwt header-name="Authorization" failed-validation-httpcode="401" failed-validation-error-message="Unauthorized">
      <openid-config url="{0}/.well-known/openid-configuration" />
      <audiences>
        <audience>{1}</audience>
      </audiences>
    </validate-jwt>
  </inbound>
  <backend>
    <base />
  </backend>
  <outbound>
    <base />
  </outbound>
  <on-error>
    <base />
  </on-error>
</policies>
''', authority, apiAudience)

// Developer is the cheapest tier that supports the custom TLS/cipher
// properties and the policy/tracing used by the lab. It has no SLA and is
// intended only for evaluation; the runbook measures its hourly cost and
// deletes the resource group afterwards.
resource apimService 'Microsoft.ApiManagement/service@2024-05-01' = {
  name: names.apim
  location: location
  sku: {
    name: 'Developer'
    capacity: 1
  }
  // Identidad del sistema reservada para diagnósticos o acceso autenticado al
  // backend; esta plantilla no le asigna roles todavía.
  identity: {
    type: 'SystemAssigned'
  }
  tags: {
    workload: workloadName
    environment: environmentName
    managedBy: 'bicep'
  }
  properties: {
    publisherEmail: publisherEmail
    publisherName: publisherName
    publicNetworkAccess: 'Enabled'
    virtualNetworkType: 'None'
    customProperties: {
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Protocols.Tls10': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Protocols.Tls11': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Protocols.Ssl30': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Backend.Protocols.Tls10': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Backend.Protocols.Tls11': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Backend.Protocols.Ssl30': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Protocols.Server.Http2': 'True'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TripleDes168': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_RSA_WITH_AES_128_CBC_SHA': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_RSA_WITH_AES_256_CBC_SHA': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_RSA_WITH_AES_128_CBC_SHA256': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_RSA_WITH_AES_256_CBC_SHA256': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA': 'False'
      'Microsoft.WindowsAzure.ApiManagement.Gateway.Security.Ciphers.TLS_RSA_WITH_AES_128_GCM_SHA256': 'False'
    }
    apiVersionConstraint: {
      minApiVersion: '2021-08-01'
    }
  }
}

resource apimApi 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  parent: apimService
  name: names.api
  properties: {
    displayName: 'EcommerceApi'
    description: 'API empresarial de laboratorio expuesta a traves de Azure API Management.'
    type: 'http'
    path: 'api'
    serviceUrl: 'https://${backendHostName}/api'
    protocols: [
      'https'
    ]
    subscriptionRequired: false
    apiRevision: '1'
  }
}

resource getProducts 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  parent: apimApi
  name: names.getProducts
  properties: {
    displayName: 'Listar productos'
    description: 'Devuelve el catalogo de productos.'
    method: 'GET'
    urlTemplate: '/products'
    responses: [
      {
        statusCode: 200
        description: 'Catalogo de productos.'
      }
    ]
  }
}

resource getOrders 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  parent: apimApi
  name: names.getOrders
  properties: {
    displayName: 'Listar pedidos'
    description: 'Devuelve los pedidos del usuario autenticado.'
    method: 'GET'
    urlTemplate: '/orders'
    responses: [
      {
        statusCode: 200
        description: 'Pagina de pedidos.'
      }
    ]
  }
}

resource createOrder 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  parent: apimApi
  name: names.createOrder
  properties: {
    displayName: 'Crear pedido'
    description: 'Crea un pedido para el usuario autenticado.'
    method: 'POST'
    urlTemplate: '/orders'
    responses: [
      {
        statusCode: 201
        description: 'Pedido creado.'
      }
    ]
  }
}

// The policy resource name is fixed to 'policy' by the API Management
// resource provider; scripts/check-infra-names.py allows that literal.
resource apimApiPolicy 'Microsoft.ApiManagement/service/apis/policies@2024-05-01' = {
  parent: apimApi
  name: 'policy'
  properties: {
    format: 'xml'
    value: apiPolicy
  }
}

// Registers the API with Microsoft Defender for APIs (PSRule Azure.APIM.DefenderCloud).
// Per the Defender REST API (PUT .../service/{serviceName}/providers/Microsoft.Security/apiCollections/{apiId}),
// the collection name is the APIM API revision identifier, so it matches the short API name.
// The Defender plan itself is enabled at subscription level and is not part of this lab template.
resource defenderApiCollection 'Microsoft.Security/apiCollections@2023-11-15' = {
  name: names.api
  scope: apimService
}

output apimName string = apimService.name
output apimGatewayUrl string = 'https://${apimService.name}.azure-api.net'
output apiBasePath string = '/api'
