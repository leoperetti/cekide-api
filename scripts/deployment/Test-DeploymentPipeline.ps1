[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:passed = 0

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-Fails([scriptblock] $Action, [string] $Message) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    Assert-True $failed $Message
}

function Test-Case([string] $Name, [scriptblock] $Action) {
    & $Action
    $script:passed++
    Write-Output "PASS: $Name"
}

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$artifactValidator = Join-Path $PSScriptRoot 'Test-ReleaseArtifact.ps1'
$deploymentScript = Join-Path $PSScriptRoot 'Invoke-EnvironmentDeployment.ps1'
$migrationScript = Join-Path $PSScriptRoot 'Invoke-EnvironmentMigration.ps1'
$workflowPath = Join-Path $repositoryRoot '.github\workflows\deploy-cekide-api.yml'
if (-not (Test-Path -LiteralPath $artifactValidator) -or
    -not (Test-Path -LiteralPath $deploymentScript) -or
    -not (Test-Path -LiteralPath $migrationScript) -or
    -not (Test-Path -LiteralPath $workflowPath)) {
    throw 'Release validation script or deployment workflow is missing.'
}

$fixture = Join-Path ([System.IO.Path]::GetTempPath()) "cekide-release-test-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    $apiPath = Join-Path $fixture 'api.zip'
    $migrationPath = Join-Path $fixture 'cekide-migrations'
    [System.IO.File]::WriteAllText($apiPath, 'synthetic-api-package')
    [System.IO.File]::WriteAllText($migrationPath, 'synthetic-migration-bundle')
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
        version = 'test'
        commit = $commit
        runtime = 'linux-x64'
        releaseSha256 = $releaseHash
        files = @{
            api = @{ path = 'api.zip'; sha256 = $apiHash }
            migrations = @{ path = 'cekide-migrations'; sha256 = $migrationHash }
        }
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fixture 'release.json')

    Test-Case 'valid release manifest and component hashes are accepted' {
        & $artifactValidator -ArtifactDirectory $fixture | Out-Null
    }
    Test-Case 'tampered component is rejected' {
        [System.IO.File]::AppendAllText($migrationPath, 'tampered')
        Assert-Fails { & $artifactValidator -ArtifactDirectory $fixture } 'Tampered migration bundle was accepted.'
    }
    Test-Case 'artifact path traversal is rejected' {
        $manifestPath = Join-Path $fixture 'release.json'
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        $manifest.files.api.path = '..\outside.zip'
        $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath
        Assert-Fails { & $artifactValidator -ArtifactDirectory $fixture } 'Path traversal in release manifest was accepted.'
    }
}
finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force
}

$workflow = Get-Content -LiteralPath $workflowPath -Raw
$deployment = Get-Content -LiteralPath $deploymentScript -Raw
$migration = Get-Content -LiteralPath $migrationScript -Raw
$productionJobMatch = [regex]::Match(
    $workflow,
    '(?ms)^  production:\s*\r?\n(?<body>.*?)(?=^  [A-Za-z0-9_-]+:\s*$|\z)'
)
if (-not $productionJobMatch.Success) {
    throw 'Production deployment job is missing.'
}
$productionJob = $productionJobMatch.Groups['body'].Value
Test-Case 'workflow limits Staging to main pushes or explicit manual selection' {
    Assert-True ($workflow -match '(?s)pull_request:\s*\r?\n\s*branches:\s*\[main\]') 'Pull request trigger is missing.'
    Assert-True ($workflow -match '(?s)push:\s*\r?\n\s*branches:\s*\[main\]') 'Main push trigger is missing.'
    Assert-True ($workflow -match '(?m)^  workflow_dispatch:') 'Manual deployment trigger is missing.'
    $stagingJobMatch = [regex]::Match(
        $workflow,
        '(?ms)^  staging:\s*\r?\n(?<body>.*?)(?=^  [A-Za-z0-9_-]+:\s*$|\z)'
    )
    Assert-True $stagingJobMatch.Success 'Staging deployment job is missing.'
    Assert-True ($stagingJobMatch.Groups['body'].Value -match "github.event_name == 'push'") 'Staging must deploy from main pushes.'
    Assert-True ($stagingJobMatch.Groups['body'].Value -match "inputs.target == 'staging'") 'Manual Staging target is missing.'
}
Test-Case 'production is manual and uses the protected environment' {
    Assert-True ($productionJob -match "github.event_name == 'workflow_dispatch'") 'Production must require workflow_dispatch.'
    Assert-True ($productionJob -match "inputs.target == 'production'") 'Production must require explicit target selection.'
    Assert-True ($productionJob -notmatch "github.event_name == 'push'") 'Production must not deploy from pushes.'
    Assert-True ($productionJob -match '(?m)^\s+environment:\s*production\s*$') 'Production environment protection is missing.'
}
Test-Case 'deployment connections come from environment vaults' {
    Assert-True ($workflow.Contains('cekide-key-vault-staging')) 'Staging must read from its Key Vault.'
    Assert-True ($workflow.Contains('cekide-key-vault-prod')) 'Production must read from its Key Vault.'
    Assert-True (-not $workflow.Contains('Authentication=Active Directory Default;TrustServerCertificate=False"')) 'Do not hardcode migration connections in the workflow.'
    Assert-True (-not $workflow.Contains('secrets.')) 'Repository secrets must not be used for Azure deployment.'
}
Test-Case 'deployment jobs verify the immutable release without rebuilding it' {
    Assert-True ($deployment.Contains('Test-ReleaseArtifact.ps1')) 'Deployment release hash verification is missing.'
    Assert-True ($migration.Contains('Test-ReleaseArtifact.ps1')) 'Migration release hash verification is missing.'
    Assert-True (-not ($workflow -match '(?s)staging:.*?dotnet publish')) 'Staging deployment must not rebuild the API.'
    Assert-True (-not ($workflow -match '(?s)production:.*?dotnet publish')) 'Production deployment must not rebuild the API.'
    Assert-True (-not $workflow.Contains('publish-profile')) 'Long-lived publish profile authentication is prohibited.'
}
Test-Case 'workflow has no competing routes or destructive rollback commands' {
    $legacyWorkflows = @(
        (Join-Path $repositoryRoot '.github\workflows\main_cekide-api.yml'),
        (Join-Path $repositoryRoot '.github\workflows\main_cekide-api-staging.yml')
    )
    Assert-True (-not (@($legacyWorkflows | Where-Object { Test-Path -LiteralPath $_ }).Count)) 'A competing deployment workflow remains.'
    $deploymentCode = "$workflow`n$deployment`n$migration"
    Assert-True (-not ($deploymentCode -match '(?im)^\s*(?:&\s*)?(?:az\s+sql\s+db\s+restore|dotnet\s+ef\s+migrations\s+remove)\b')) 'Destructive rollback commands are prohibited.'
}
Test-Case 'SQL firewall cleanup precedes app start and covers partial open failures' {
    $cleanupGate = $deployment.IndexOf('$firewallCleanupRequired = $true', [StringComparison]::Ordinal)
    $openOperation = $deployment.IndexOf('-Operation Open', [StringComparison]::Ordinal)
    $finallyBlock = $deployment.IndexOf('finally {', $openOperation, [StringComparison]::Ordinal)
    $closeOperation = $deployment.IndexOf('-Operation Close', $finallyBlock, [StringComparison]::Ordinal)
    $startApplication = $deployment.IndexOf('az webapp start', $closeOperation, [StringComparison]::Ordinal)
    Assert-True ($cleanupGate -ge 0 -and $cleanupGate -lt $openOperation) 'Firewall cleanup must be armed before opening access.'
    Assert-True ($finallyBlock -gt $openOperation -and $finallyBlock -lt $closeOperation) 'Firewall cleanup must run in finally.'
    Assert-True ($closeOperation -ge 0 -and $closeOperation -lt $startApplication) 'The application must remain stopped if firewall cleanup fails.'
}

Write-Output "PASS: $script:passed deployment-pipeline checks."
