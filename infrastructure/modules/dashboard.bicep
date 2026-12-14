// An Azure portal dashboard showing every resource one environment runs on, with the numbers that matter for
// keeping it free. Find it in the portal under Dashboard > Browse all dashboards ("Leon's Queer Calendar – <env>"),
// or open the dashboardUrl output of main.bicep.
//
// Charts read Azure Monitor platform metrics, which are free.

param name string
param title string
param location string
param tags object

param siteId string
param siteHostname string
param customDomains array
param storageId string
param publicDataUrl string
param databaseId string
param apiId string
param apiUrl string
param botJobId string
param logsId string
param budgetName string
param monthlyBudget int

var portal = 'https://portal.azure.com/#@${tenant().tenantId}/resource'
var rgId = resourceGroup().id
var publicSite = empty(customDomains) ? 'https://${siteHostname}' : 'https://${customDomains[0]}'

// Aggregation codes used by dashboard charts.
var sum = 1
var max = 3
var avg = 4
var min = 2

// One metric chart tile. Charts follow the dashboard's time picker unless they set their own timespan.
func chart(title string, resourceId string, namespace string, metrics array, useSharedTime bool, durationMs int) object => {
  type: 'Extension/HubsExtension/PartType/MonitorChartPart'
  inputs: concat(
    [
      {
        name: 'options'
        isOptional: true
        value: {
          chart: {
            title: title
            titleKind: 2
            metrics: map(metrics, m => {
              resourceMetadata: { id: resourceId }
              name: m.name
              namespace: namespace
              aggregationType: m.agg
              metricVisualization: { displayName: m.label }
            })
            visualization: {
              chartType: 2
              legendVisualization: { isVisible: true, position: 2, hideSubtitle: false }
              axisVisualization: {
                x: { isVisible: true, axisType: 2 }
                y: { isVisible: true, axisType: 1 }
              }
            }
            timespan: { relative: { duration: durationMs }, showUTCTime: false }
          }
        }
      }
    ],
    useSharedTime ? [{ name: 'sharedTimeRange', isOptional: true }] : []
  )
  settings: {}
}

func markdown(content string) object => {
  type: 'Extension/HubsExtension/PartType/MarkdownPart'
  inputs: []
  settings: {
    content: {
      settings: {
        content: content
        title: ''
        subtitle: ''
        markdownSource: 1
      }
    }
  }
}

var day = 86400000
var week = 7 * day
var month = 30 * day

var header = '''
## {0}

**Public site:** [{1}]({1}) &nbsp;·&nbsp; **API:** [{2}]({2}) &nbsp;·&nbsp; **Public data:** [events.json]({3}/data/events.json)

| | Resource | Free limit to watch |
|---|---|---|
| 🌐 | [Static Web App]({4}{5}) | Free plan, 100 GB/month data out |
| 📦 | [Storage – public snapshot + images]({4}{6}) | pennies; egress and transactions |
| ⚙️ | [API – Container App]({4}{7}) | 180,000 vCPU-s + 2M requests/month free |
| 🤖 | [Daily bot – Container Apps job]({4}{8}/executionHistory) | runs 15:00 UTC; open for run history |
| 🗄️ | [SQL database (free offer)]({4}{9}) | 100,000 vCore-s/month, then auto-pauses |
| 📜 | [Logs – Log Analytics]({4}{10}/logs) | capped at 0.1 GB/day |
| 💵 | [Cost analysis]({4}{11}/costanalysis) · [Budget]({4}{11}/budgets) | ${12}/month budget `{13}` |
'''

var headerText = format(header, title, publicSite, apiUrl, publicDataUrl, portal, siteId, storageId, apiId, botJobId, databaseId, logsId, rgId, monthlyBudget, budgetName)

resource dashboard 'Microsoft.Portal/dashboards@2020-09-01-preview' = {
  name: name
  location: location
  tags: union(tags, { 'hidden-title': title })
  properties: {
    lenses: [
      {
        order: 0
        parts: [
          // Row 1: links + every resource in the group
          {
            position: { x: 0, y: 0, colSpan: 10, rowSpan: 6 }
            metadata: markdown(headerText)
          }
          {
            position: { x: 10, y: 0, colSpan: 8, rowSpan: 6 }
            // any(): Bicep's type for dashboard parts only lists the markdown tile.
            metadata: any({
              type: 'Extension/HubsExtension/PartType/ResourceGroupMapPinnedPart'
              inputs: [
                { name: 'resourceGroup', isOptional: true }
                { name: 'id', value: rgId, isOptional: true }
              ]
            })
          }

          // Row 2: visitors (front end + public files)
          {
            position: { x: 0, y: 6, colSpan: 6, rowSpan: 4 }
            metadata: chart('Site visits', siteId, 'microsoft.web/staticsites', [
              { name: 'SiteHits', agg: sum, label: 'Hits' }
              { name: 'SiteErrors', agg: sum, label: 'Errors' }
            ], true, week)
          }
          {
            position: { x: 6, y: 6, colSpan: 6, rowSpan: 4 }
            metadata: chart('Site data out', siteId, 'microsoft.web/staticsites', [
              { name: 'BytesSent', agg: sum, label: 'Bytes sent' }
            ], true, week)
          }
          {
            position: { x: 12, y: 6, colSpan: 6, rowSpan: 4 }
            metadata: chart('Storage – reads of snapshot & images', storageId, 'microsoft.storage/storageaccounts', [
              { name: 'Transactions', agg: sum, label: 'Transactions' }
              { name: 'Egress', agg: sum, label: 'Data out' }
            ], true, week)
          }

          // Row 3: admins (API + database)
          {
            position: { x: 0, y: 10, colSpan: 6, rowSpan: 4 }
            metadata: chart('API requests', apiId, 'microsoft.app/containerapps', [
              { name: 'Requests', agg: sum, label: 'Requests' }
            ], true, week)
          }
          {
            position: { x: 6, y: 10, colSpan: 6, rowSpan: 4 }
            metadata: chart('API replicas (0 = asleep, free)', apiId, 'microsoft.app/containerapps', [
              { name: 'Replicas', agg: max, label: 'Replicas' }
              { name: 'RestartCount', agg: max, label: 'Restarts' }
            ], true, week)
          }
          {
            position: { x: 12, y: 10, colSpan: 6, rowSpan: 4 }
            metadata: chart('Database CPU', databaseId, 'microsoft.sql/servers/databases', [
              { name: 'cpu_percent', agg: avg, label: 'CPU %' }
            ], true, week)
          }

          // Row 4: free allowance for the month (own 30-day range, ignores the time picker)
          {
            position: { x: 0, y: 14, colSpan: 9, rowSpan: 4 }
            metadata: chart('SQL free allowance remaining this month (vCore-s of 100,000)', databaseId, 'microsoft.sql/servers/databases', [
              { name: 'free_amount_remaining', agg: min, label: 'Remaining' }
            ], false, month)
          }
          {
            position: { x: 9, y: 14, colSpan: 9, rowSpan: 4 }
            metadata: chart('Storage used', storageId, 'microsoft.storage/storageaccounts', [
              { name: 'UsedCapacity', agg: avg, label: 'Used capacity' }
            ], false, month)
          }
        ]
      }
    ]
    metadata: {
      model: {
        timeRange: {
          value: { relative: { duration: 24, timeUnit: 1 } }
          type: 'MsPortalFx.Composition.Configuration.ValueTypes.TimeRange'
        }
        filterLocale: { value: 'en-us' }
        filters: {
          value: {
            MsPortalFx_TimeRange: {
              model: { format: 'local', granularity: 'auto', relative: '7d' }
              displayCache: { name: 'Local Time', value: 'Past 7 days' }
              filteredPartIds: []
            }
          }
        }
      }
    }
  }
}

output id string = dashboard.id
output url string = '${portal}${dashboard.id}'
