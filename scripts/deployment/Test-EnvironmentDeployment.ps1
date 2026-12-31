[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$global:CekideDeploymentTestAzureCalls = [System.Collections.Generic.List[object]]::new()
$global:CekideDeploymentTestFirewallRules = @{}
$global:CekideDeploymentTestSubscription = '948a8f49-fd90-40d9-8fa9-12f722768a7a'
$global:CekideDeploymentTestTenant = 'b7bd0c07-88dc-4c47-81ba-608fd7607a82'
$global:CekideDeploymentTestClientId = '592310f3-be13-498a-bf41-eda2d8762698'

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function az {
    $arguments = @($args)
    $global:CekideDeploymentTestAzureCalls.Add($arguments)
    $global:LASTEXITCODE = 0

    if ($arguments[0] -eq 'account') {
        $queryIndex = [Array]::IndexOf($arguments, '--query')
        if ($queryIndex -ge 0 -and $arguments[$queryIndex + 1] -eq 'id') {
            return $global:CekideDeploymentTestSubscription
        }
        return (@{
            subscription = $global:CekideDeploymentTestSubscription
            tenant = $global:CekideDeploymentTestTenant
            clientId = $global:CekideDeploymentTestClientId
            identityType = 'servicePrincipal'
        } | ConvertTo-Json -Compress)
    }

    if ($arguments[0] -eq 'webapp' -and $arguments[1] -eq 'show') {
        return 'Running'
    }
    if ($arguments[0] -eq 'webapp' -and $arguments[1] -in @('stop', 'deploy', 'start')) {
        return
    }

    if ($arguments[0] -eq 'sql' -and $arguments[1] -eq 'server' -and
        $arguments[2] -eq 'firewall-rule') {
        $operation = $arguments[3]
        if ($operation -eq 'list') {
            return ConvertTo-Json -InputObject @($global:CekideDeploymentTestFirewallRules.Values) -Depth 5
        }

        $name = $arguments[[Array]::IndexOf($arguments, '--name') + 1]
        if ($operation -eq 'create') {
            $rule = @{
                name = $name
                startIpAddress = $arguments[[Array]::IndexOf($arguments, '--start-ip-address') + 1]
                endIpAddress = $arguments[[Array]::IndexOf($arguments, '--end-ip-address') + 1]
            }
            $global:CekideDeploymentTestFirewallRules[$name] = $rule
            return $rule | ConvertTo-Json -Compress
        }
        if ($operation -eq 'delete') {
            $global:CekideDeploymentTestFirewallRules.Remove($name) | Out-Null
            return
        }
    }

    $global:LASTEXITCODE = 1
    return 'Unexpected synthetic Azure CLI command.'
}

function Invoke-RestMethod {
    param([string] $Uri, [int] $TimeoutSec)
    if ($Uri -cne 'https://api.ipify.org' -or $TimeoutSec -ne 30) {
        throw 'Unexpected synthetic runner IP request.'
    }
    return '203.0.113.8'
}

$temporaryRoot = Join-Path ([System.IO.Path]::GetTempPath()) "cekide-deployment-test-$([guid]::NewGuid().ToString('N'))"
$previousRunId = $env:GITHUB_RUN_ID
$previousRunAttempt = $env:GITHUB_RUN_ATTEMPT
try {
    $deploymentScripts = Join-Path $PSScriptRoot 'Invoke-EnvironmentDeployment.ps1'
    $deploymentFolder = New-Item -ItemType Directory -Path (Join-Path $temporaryRoot 'scripts') -Force
    Copy-Item -LiteralPath $deploymentScripts -Destination $deploymentFolder.FullName
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-ReleaseArtifact.ps1') -Destination $deploymentFolder.FullName
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Set-RunnerSqlFirewall.ps1') -Destination $deploymentFolder.FullName
    [System.IO.File]::WriteAllText(
        (Join-Path $deploymentFolder.FullName 'Invoke-EnvironmentMigration.ps1'),
        "throw 'Synthetic migration failure'"
    )

    $artifactDirectory = New-Item -ItemType Directory -Path (Join-Path $temporaryRoot 'artifact') -Force
    $apiPath = Join-Path $artifactDirectory.FullName 'api.zip'
    $migrationPath = Join-Path $artifactDirectory.FullName 'cekide-migrations'
    [System.IO.File]::WriteAllText($apiPath, 'synthetic API package')
    [System.IO.File]::WriteAllText($migrationPath, 'synthetic migration bundle')
    $apiHash = (Get-FileHash -LiteralPath $apiPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $migrationHash = (Get-FileHash -LiteralPath $migrationPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $commit = '0123456789abcdef0123456789abcdef01234567'
    $releaseInput = "$commit`n$apiHash`n$migrationHash`n"
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $releaseHashBytes = $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($releaseInput))
        $releaseHash = ([BitConverter]::ToString($releaseHashBytes)).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $sha256.Dispose()
    }
    @{
        schemaVersion = 1
        application = 'cekide-api'
        version = 'synthetic'
        commit = $commit
        runtime = 'linux-x64'
        releaseSha256 = $releaseHash
        files = @{
            api = @{ path = 'api.zip'; sha256 = $apiHash }
            migrations = @{ path = 'cekide-migrations'; sha256 = $migrationHash }
        }
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $artifactDirectory.FullName 'release.json')

    $env:GITHUB_RUN_ID = '12345'
    $env:GITHUB_RUN_ATTEMPT = '1'
    $migrationFailed = $false
    try {
        & (Join-Path $deploymentFolder.FullName 'Invoke-EnvironmentDeployment.ps1') `
            -Environment staging `
            -ArtifactDirectory $artifactDirectory.FullName `
            -ReadinessUri 'https://ready.example.com/health'
    }
    catch {
        $migrationFailed = $_.Exception.Message -like '*Synthetic migration failure*'
        if (-not $migrationFailed) { throw }
    }

    Assert-True $migrationFailed 'Synthetic migration failure was not propagated.'
    Assert-True ($global:CekideDeploymentTestFirewallRules.Count -eq 0) 'Temporary SQL firewall rule was not removed.'
    $commands = @($global:CekideDeploymentTestAzureCalls | ForEach-Object { $_ -join ' ' })
    Assert-True (@($commands | Where-Object { $_ -like 'webapp stop *' }).Count -eq 1) 'The app was not stopped before migration.'
    Assert-True (@($commands | Where-Object { $_ -like 'webapp deploy *' }).Count -eq 1) 'The synthetic API package was not deployed.'
    Assert-True (@($commands | Where-Object { $_ -like 'webapp start *' }).Count -eq 0) 'The app started after migration failure.'
    Write-Output 'PASS: migration failure stops deployment, removes temporary SQL access, and leaves the app stopped.'
}
finally {
    $env:GITHUB_RUN_ID = $previousRunId
    $env:GITHUB_RUN_ATTEMPT = $previousRunAttempt
    if (Test-Path -LiteralPath $temporaryRoot) {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force
    }
}
