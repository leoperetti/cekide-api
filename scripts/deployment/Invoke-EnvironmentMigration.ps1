[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('staging', 'production')]
    [string] $Environment,

    [Parameter(Mandatory = $true)]
    [string] $ArtifactDirectory,

    [string] $ConnectionStringVariable = 'CekideDatabaseConnectionString'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$database = if ($Environment -eq 'staging') { 'cekide-db-staging' } else { 'cekide-db' }
$connectionString = [Environment]::GetEnvironmentVariable($ConnectionStringVariable)
if ([string]::IsNullOrWhiteSpace($connectionString)) {
    throw "$ConnectionStringVariable must be supplied by the approved environment identity."
}

$connectionParts = @{}
foreach ($part in $connectionString.Split(';')) {
    if ([string]::IsNullOrWhiteSpace($part)) { continue }
    $separator = $part.IndexOf('=')
    if ($separator -lt 1) { throw 'The migration connection string is malformed.' }
    $connectionParts[$part.Substring(0, $separator).Trim().ToLowerInvariant()] =
        $part.Substring($separator + 1).Trim()
}

$server = $connectionParts['server']
if ([string]::IsNullOrWhiteSpace($server)) { $server = $connectionParts['data source'] }
$server = $server -replace '^tcp:', '' -replace ',1433$', ''
$targetDatabase = $connectionParts['initial catalog']
if ([string]::IsNullOrWhiteSpace($targetDatabase)) { $targetDatabase = $connectionParts['database'] }
$authentication = $connectionParts['authentication']

if ($server -cne 'cekide.database.windows.net' -or
    $targetDatabase -cne $database -or
    $authentication -cne 'Active Directory Default' -or
    $connectionParts.ContainsKey('user id') -or
    $connectionParts.ContainsKey('uid') -or
    $connectionParts.ContainsKey('password') -or
    $connectionParts.ContainsKey('pwd') -or
    $connectionParts['trustservercertificate'] -match '^(true|yes)$') {
    throw "Migration credentials must target the assigned Azure SQL database '$database' using Azure identity and verified TLS."
}

$artifactRoot = (Resolve-Path -LiteralPath $ArtifactDirectory).Path
$validator = Join-Path $PSScriptRoot 'Test-ReleaseArtifact.ps1'
& $validator -ArtifactDirectory $artifactRoot | Out-Null
$manifest = Get-Content -LiteralPath (Join-Path $artifactRoot 'release.json') -Raw | ConvertFrom-Json
$bundlePath = Join-Path $artifactRoot $manifest.files.migrations.path

$mutex = [System.Threading.Mutex]::new($false, "cekide-migration-$Environment")
$ownsMutex = $false
try {
    $ownsMutex = $mutex.WaitOne(0)
    if (-not $ownsMutex) {
        throw "A $Environment database migration is already running."
    }

    if (-not (Test-Path -LiteralPath $bundlePath -PathType Leaf)) {
        throw 'The verified migration bundle is missing.'
    }
    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
            [System.Runtime.InteropServices.OSPlatform]::Windows)) {
        throw 'The approved release migration bundle targets the Linux GitHub Actions runner.'
    }

    & $bundlePath
    if ($LASTEXITCODE -ne 0) {
        throw "Migration bundle failed for $Environment with exit code $LASTEXITCODE; no retry or rollback was attempted."
    }

    Write-Output "Migration bundle $($manifest.version) completed for $Environment ($database)."
}
finally {
    if ($ownsMutex) {
        $mutex.ReleaseMutex()
    }
    $mutex.Dispose()
}
