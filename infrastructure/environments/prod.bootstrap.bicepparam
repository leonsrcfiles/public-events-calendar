// One-time setup for production (see bootstrap.bicep).
using '../bootstrap.bicep'

param environmentName = 'prod'
param location = 'westus2'
// As GitHub writes it in its sign-in token (owner and repo with their numeric ids). If GitHub Actions fails with
// AADSTS700213, copy the part between 'repo:' and ':environment' from that error here and run bootstrap.ps1 again.
param githubRepository = 'leonsrcfiles@186244154/public-events-calendar@1487708228'
