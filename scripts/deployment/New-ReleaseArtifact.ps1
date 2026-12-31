[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $OutputDirectory,

    [ValidateSet('linux-x64')]
    [string] $Runtime = 'linux-x64'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)

Push-Location $repositoryRoot
try {
    $gitStatus = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0) {
        throw 'Unable to verify the source revision with Git.'
    }
    if (-not [string]::IsNullOrWhiteSpace(($gitStatus -join "`n"))) {
        throw 'Release artifacts require a clean Git worktree so the recorded commit identifies the built source.'
    }

    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') {
        throw 'Unable to determine the exact source commit.'
    }
}
finally {
    Pop-Location
}

if (Test-Path -LiteralPath $outputPath) {
    throw 'OutputDirectory must not already exist.'
}

$dotnetEf = & dotnet ef --version 2>&1
if ($LASTEXITCODE -ne 0) {
    throw 'The dotnet-ef tool is required to build the migration bundle.'
}

$workingDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "cekide-release-$([guid]::NewGuid().ToString('N'))"
$apiDirectory = Join-Path $workingDirectory 'api'
$migrationBundle = Join-Path $workingDirectory 'cekide-migrations'
$artifactDirectory = Join-Path $workingDirectory 'artifact'
$temporaryConnection = 'Server=localhost;Database=cekide_attendance_test_bundle_build;Integrated Security=true;TrustServerCertificate=true'
$previousConnection = [Environment]::GetEnvironmentVariable('CekideDatabaseConnectionString')

try {
    New-Item -ItemType Directory -Path $apiDirectory, $artifactDirectory -Force | Out-Null
    [Environment]::SetEnvironmentVariable('CekideDatabaseConnectionString', $temporaryConnection)

    Push-Location $repositoryRoot
    try {
        & dotnet restore 'cekide-api.slnx' --runtime $Runtime
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet restore failed for release runtime $Runtime."
        }

        & dotnet publish 'src\CekideApi\CekideApi.csproj' `
            --configuration Release `
            --no-restore `
            --output $apiDirectory
        if ($LASTEXITCODE -ne 0) {
            throw 'dotnet publish failed while building the release API package.'
        }

        & dotnet build 'src\CekideApi\CekideApi.csproj' `
            --configuration Release `
            --no-restore `
            --runtime $Runtime
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed for migration bundle runtime $Runtime."
        }

        & dotnet ef migrations bundle `
            --project 'src\CekideApi.Infrastructure\CekideApi.Infrastructure.csproj' `
            --startup-project 'src\CekideApi\CekideApi.csproj' `
            --configuration Release `
            --no-build `
            --self-contained `
            --runtime $Runtime `
            --output $migrationBundle
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $migrationBundle -PathType Leaf)) {
            throw 'dotnet ef failed to create the migration bundle.'
        }
    }
    finally {
        Pop-Location
    }

    $apiPackage = Join-Path $artifactDirectory 'api.zip'
    Compress-Archive -Path (Join-Path $apiDirectory '*') -DestinationPath $apiPackage
    $bundlePackage = Join-Path $artifactDirectory 'cekide-migrations'
    Copy-Item -LiteralPath $migrationBundle -Destination $bundlePackage
    if ($Runtime -eq 'linux-x64' -and
        [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
            [System.Runtime.InteropServices.OSPlatform]::Linux)) {
        & chmod +x $bundlePackage
        if ($LASTEXITCODE -ne 0) {
            throw 'Unable to mark the Linux migration bundle as executable.'
        }
    }

    $apiHash = (Get-FileHash -LiteralPath $apiPackage -Algorithm SHA256).Hash.ToLowerInvariant()
    $migrationHash = (Get-FileHash -LiteralPath $bundlePackage -Algorithm SHA256).Hash.ToLowerInvariant()
    $version = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_RUN_NUMBER)) {
        "$($env:GITHUB_RUN_NUMBER)-$($commit.Substring(0, 12))"
    }
    else {
        "local-$($commit.Substring(0, 12))"
    }
    $releaseInput = "$commit`n$apiHash`n$migrationHash`n"
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $releaseHashBytes = $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($releaseInput))
        $releaseHash = ([BitConverter]::ToString($releaseHashBytes)).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $sha256.Dispose()
    }

    $manifest = [ordered]@{
        schemaVersion = 1
        application = 'cekide-api'
        version = $version
        commit = $commit
        runtime = $Runtime
        releaseSha256 = $releaseHash
        files = [ordered]@{
            api = [ordered]@{ path = 'api.zip'; sha256 = $apiHash }
            migrations = [ordered]@{ path = 'cekide-migrations'; sha256 = $migrationHash }
        }
    }
    $manifestPath = Join-Path $artifactDirectory 'release.json'
    $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8

    New-Item -ItemType Directory -Path $outputPath | Out-Null
    Copy-Item -Path (Join-Path $artifactDirectory '*') -Destination $outputPath
    Write-Output "Release artifact created for commit $commit with SHA-256 $releaseHash."
}
finally {
    [Environment]::SetEnvironmentVariable('CekideDatabaseConnectionString', $previousConnection)
    if (Test-Path -LiteralPath $workingDirectory) {
        Remove-Item -LiteralPath $workingDirectory -Recurse -Force
    }
}
