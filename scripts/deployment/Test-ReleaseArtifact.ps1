[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ArtifactDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$artifactRoot = (Resolve-Path -LiteralPath $ArtifactDirectory).Path
$manifestPath = Join-Path $artifactRoot 'release.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw 'Release manifest is missing.'
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or
    $manifest.application -cne 'cekide-api' -or
    $manifest.commit -notmatch '^[0-9a-f]{40}$' -or
    $manifest.releaseSha256 -notmatch '^[0-9a-f]{64}$') {
    throw 'Release manifest has an unsupported format or invalid source identity.'
}

$apiPath = [System.IO.Path]::GetFullPath((Join-Path $artifactRoot $manifest.files.api.path))
$migrationPath = [System.IO.Path]::GetFullPath((Join-Path $artifactRoot $manifest.files.migrations.path))
if (-not $apiPath.StartsWith($artifactRoot + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    -not $migrationPath.StartsWith($artifactRoot + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    -not (Test-Path -LiteralPath $apiPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $migrationPath -PathType Leaf)) {
    throw 'Release manifest paths must resolve to files inside the artifact directory.'
}

$apiHash = (Get-FileHash -LiteralPath $apiPath -Algorithm SHA256).Hash.ToLowerInvariant()
$migrationHash = (Get-FileHash -LiteralPath $migrationPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($apiHash -cne $manifest.files.api.sha256 -or
    $migrationHash -cne $manifest.files.migrations.sha256) {
    throw 'Release artifact component hash does not match the manifest.'
}

$releaseInput = "$($manifest.commit)`n$apiHash`n$migrationHash`n"
$sha256 = [System.Security.Cryptography.SHA256]::Create()
try {
    $releaseHashBytes = $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($releaseInput))
    $releaseHash = ([BitConverter]::ToString($releaseHashBytes)).Replace('-', '').ToLowerInvariant()
}
finally {
    $sha256.Dispose()
}

if ($releaseHash -cne $manifest.releaseSha256) {
    throw 'Release SHA-256 does not match the artifact contents.'
}

Write-Output "Validated release $($manifest.version) from commit $($manifest.commit), SHA-256 $releaseHash."
