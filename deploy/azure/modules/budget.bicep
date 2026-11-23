// Monthly cost budget for the resource group with e-mail alerts (80 % actual, 100 % forecasted).
// A budget only alerts - it never stops resources. Requires an offer type that supports Cost Management budgets
// (e.g. Pay-As-You-Go, EA, MCA) and Contributor/Cost Management Contributor rights for the deploying identity.

param name string

@description('Monthly amount in the billing currency of the subscription (e.g. 5 = 5 USD).')
param amount int

param contactEmails array

@description('First day of a month, yyyy-MM-dd. Must not be before the current month when the budget is created.')
param startDate string

resource budget 'Microsoft.Consumption/budgets@2026-06-01' = {
  name: name
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: { startDate: startDate }
    notifications: {
      actual80: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: contactEmails
      }
      forecasted100: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: contactEmails
      }
    }
  }
}
