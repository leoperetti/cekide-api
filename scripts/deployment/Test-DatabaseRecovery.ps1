[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('production')]
    [string] $Environment,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^https://\S+$')]
    [string] $RecoveryEvidenceReference
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$databaseName = 'cekide-db'
$database = & az sql db show `
    --resource-group CEKIDE `
    --server cekide `
    --name $databaseName `
    --query '{name:name,status:status,earliestRestoreDate:earliestRestoreDate}' `
    --output json `
    --only-show-errors 2>$null
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace(($database -join ''))) {
    throw 'Unable to verify Azure SQL recovery metadata for the approved production database.'
}

$recovery = ($database -join "`n") | ConvertFrom-Json
if ($recovery.name -cne $databaseName -or
    $recovery.status -ne 'Online' -or
    [string]::IsNullOrWhiteSpace($recovery.earliestRestoreDate)) {
    throw 'Production database is not online or has no available point-in-time recovery metadata.'
}

Write-Output "Recovery metadata is available for $databaseName; review evidence reference $RecoveryEvidenceReference before deployment."
