import { roles } from 'roles.bicep'

param location string
param name string
param apiPrincipalId string
param functionsPrincipalId string

// the emulator's file, so there is one list of topics, subscriptions and filters
var topology = loadJsonContent('../servicebus/config.json').UserConfig.Namespaces[0].Topics[0]

// a new subscription gets a $Default rule that lets everything in, and rules add up.
// Taking its name for the first filter replaces it
var rules = flatten(map(
  topology.Subscriptions,
  subscription =>
    map(subscription.?Rules ?? [], (rule, i) => {
      subscription: subscription.Name
      name: i == 0 ? '$Default' : rule.Name
      label: rule.Properties.CorrelationFilter.Label
    })
))

resource namespace 'Microsoft.ServiceBus/namespaces@2026-01-01' = {
  name: name
  location: location
  // topics need Standard
  sku: { name: 'Standard', tier: 'Standard' }
  properties: { disableLocalAuth: true, minimumTlsVersion: '1.2' }

  resource topic 'topics' = {
    name: topology.Name
    // the emulator's one hour is for local runs; a weekend outage shouldn't lose a transfer
    properties: { defaultMessageTimeToLive: 'P14D' }
  }
}

resource subscriptions 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2026-01-01' = [
  for subscription in topology.Subscriptions: {
    parent: namespace::topic
    name: subscription.Name
    properties: {
      lockDuration: subscription.Properties.LockDuration
      maxDeliveryCount: subscription.Properties.MaxDeliveryCount
      deadLetteringOnMessageExpiration: true
    }
  }
]

resource filters 'Microsoft.ServiceBus/namespaces/topics/subscriptions/rules@2026-01-01' = [
  for rule in rules: {
    name: '${name}/${topology.Name}/${rule.subscription}/${rule.name}'
    properties: {
      filterType: 'CorrelationFilter'
      correlationFilter: { label: rule.label }
    }
    dependsOn: [subscriptions]
  }
]

resource apiSends 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(namespace::topic.id, 'api', roles.serviceBusSender)
  scope: namespace::topic
  properties: {
    principalId: apiPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusSender)
  }
}

resource activity 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2026-01-01' existing = {
  parent: namespace::topic
  name: 'activity'
}

resource apiReadsActivity 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(activity.id, 'api', roles.serviceBusReceiver)
  scope: activity
  properties: {
    principalId: apiPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusReceiver)
  }
  dependsOn: [subscriptions]
}

// owner of the namespace: the scaler has to read how long the subscription is, and receiver can't
resource functionsOwnBus 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(namespace.id, 'functions', roles.serviceBusOwner)
  scope: namespace
  properties: {
    principalId: functionsPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.serviceBusOwner)
  }
}

output name string = namespace.name
