[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('staging', 'production')]
    [string] $Environment,

    [Parameter(Mandatory = $true)]
    [string] $ArtifactDirectory,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^https://\S+$')]
    [string] $ReadinessUri,

    [ValidatePattern('^https://\S+$')]
    [string] $RecoveryEvidenceReference
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$expected = if ($Environment -eq 'staging') {
    @{ WebApp = 'cekide-api-staging'; Database = 'cekide-db-staging' }
}
else {
    @{ WebApp = 'cekide-api'; Database = 'cekide-db' }
}

$artifactRoot = (Resolve-Path -LiteralPath $ArtifactDirectory).Path
$validator = Join-Path $PSScriptRoot 'Test-ReleaseArtifact.ps1'
& $validator -ArtifactDirectory $artifactRoot | Out-Null
$manifest = Get-Content -LiteralPath (Join-Path $artifactRoot 'release.json') -Raw | ConvertFrom-Json
$apiPackage = Join-Path $artifactRoot $manifest.files.api.path

$readiness = [Uri]::new($ReadinessUri, [UriKind]::Absolute)
if ($readiness.Scheme -ne 'https' -or
    -not [string]::IsNullOrEmpty($readiness.UserInfo) -or
    -not [string]::IsNullOrEmpty($readiness.Query)) {
    throw 'ReadinessUri must be an HTTPS URL without embedded credentials or query values.'
}
if ($Environment -eq 'production' -and [string]::IsNullOrWhiteSpace($RecoveryEvidenceReference)) {
    throw 'Production deployment requires verified recovery evidence before the application is stopped.'
}

if ($Environment -eq 'production') {
    & (Join-Path $PSScriptRoot 'Test-DatabaseRecovery.ps1') `
        -Environment production `
        -RecoveryEvidenceReference $RecoveryEvidenceReference | Out-Null
}

$subscriptionId = (& az account show --query id --output tsv --only-show-errors 2>$null).Trim()
if ($LASTEXITCODE -ne 0 -or $subscriptionId -notmatch '^[0-9a-fA-F-]{36}$') {
    throw 'Azure CLI is not authenticated to a valid subscription.'
}
$state = (& az webapp show --resource-group CEKIDE --name $expected.WebApp --query state --output tsv --only-show-errors 2>$null).Trim()
if ($LASTEXITCODE -ne 0 -or $state -cne 'Running') {
    throw "$($expected.WebApp) must already be running; no state change was made."
}

$firewallScript = Join-Path $PSScriptRoot 'Set-RunnerSqlFirewall.ps1'
$runId = $env:GITHUB_RUN_ID
$runAttempt = $env:GITHUB_RUN_ATTEMPT
if ($runId -notmatch '^[1-9][0-9]{0,19}$' -or $runAttempt -notmatch '^[1-9][0-9]{0,9}$') {
    throw 'GitHub Actions run identifiers are required to scope temporary SQL firewall access.'
}

$firewallCleanupRequired = $false
$migrationSucceeded = $false
$deploymentFailure = $null
try {
    $firewallCleanupRequired = $true
    & $firewallScript `
        -Operation Open `
        -Environment $Environment `
        -SubscriptionId $subscriptionId `
        -RunId $runId `
        -RunAttempt $runAttempt

    & az webapp stop --resource-group CEKIDE --name $expected.WebApp --only-show-errors --output none
    if ($LASTEXITCODE -ne 0) { throw "Unable to stop $($expected.WebApp) before deployment." }

    & az webapp deploy `
        --resource-group CEKIDE `
        --name $expected.WebApp `
        --src-path $apiPackage `
        --type zip `
        --restart false `
        --only-show-errors `
        --output none
    if ($LASTEXITCODE -ne 0) { throw "API deployment failed for $Environment; the Web App will remain stopped." }

    & (Join-Path $PSScriptRoot 'Invoke-EnvironmentMigration.ps1') `
        -Environment $Environment `
        -ArtifactDirectory $artifactRoot
    $migrationSucceeded = $true
}
catch {
    $deploymentFailure = $_
    throw
}
finally {
    if ($firewallCleanupRequired) {
        try {
            & $firewallScript `
                -Operation Close `
                -Environment $Environment `
                -SubscriptionId $subscriptionId `
                -RunId $runId `
                -RunAttempt $runAttempt
        }
        catch {
            if ($null -ne $deploymentFailure) {
                throw "Deployment failed: $($deploymentFailure.Exception.Message) Firewall cleanup also failed: $($_.Exception.Message)"
            }
            throw
        }
    }
}

if (-not $migrationSucceeded) {
    throw "Migration did not complete successfully for $Environment."
}

& az webapp start --resource-group CEKIDE --name $expected.WebApp --only-show-errors --output none
if ($LASTEXITCODE -ne 0) { throw "Migration succeeded, but $($expected.WebApp) could not be started." }

try {
    $deadline = [DateTime]::UtcNow.AddMinutes(5)
    $response = $null
    do {
        try {
            $response = Invoke-WebRequest -Uri $readinessUri -Method Get -TimeoutSec 15
            if ([int]$response.StatusCode -eq 200) { break }
        }
        catch {
            Start-Sleep -Seconds 5
        }
    } while ([DateTime]::UtcNow -lt $deadline)

    if ($null -eq $response -or [int]$response.StatusCode -ne 200) {
        throw "Readiness check failed after deployment to $Environment."
    }
}
catch {
    & az webapp stop --resource-group CEKIDE --name $expected.WebApp --only-show-errors --output none
    if ($LASTEXITCODE -ne 0) {
        throw "Readiness failed and $($expected.WebApp) could not be stopped; investigate immediately."
    }
    throw
}

if (-not $migrationSucceeded) {
    throw "Migration did not complete successfully for $Environment."
}

Write-Output "Deployment succeeded for $Environment using release $($manifest.version), SHA-256 $($manifest.releaseSha256)."
