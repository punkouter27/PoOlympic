@description('Azure Storage Account name for PoOlympic ELO Table Storage (globally unique, 3-24 lowercase letters/numbers).')
param storageAccountName string = 'stpoolympic'

@description('Azure region for the storage account.')
param location string = resourceGroup().location

resource eloStorage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource tableService 'Microsoft.Storage/storageAccounts/tableServices@2023-05-01' = {
  parent: eloStorage
  name: 'default'
}

resource eloAgentsTable 'Microsoft.Storage/storageAccounts/tableServices/tables@2023-05-01' = {
  parent: tableService
  name: 'EloAgents'
}

resource eloMatchesTable 'Microsoft.Storage/storageAccounts/tableServices/tables@2023-05-01' = {
  parent: tableService
  name: 'EloMatches'
}

resource eloStateTable 'Microsoft.Storage/storageAccounts/tableServices/tables@2023-05-01' = {
  parent: tableService
  name: 'EloState'
}

output storageAccountName string = eloStorage.name
output tableEndpoint string = eloStorage.properties.primaryEndpoints.table
