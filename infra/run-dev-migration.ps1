param(
	[Parameter(Mandatory)][string]$ResourceGroup,
	[Parameter(Mandatory)][string]$JobName,
	[Parameter(Mandatory)][string]$Image,
	[Parameter(Mandatory)][string]$TrustedImage,
	[Parameter(Mandatory)][string]$TrustedRevision,
	[Parameter(Mandatory)][string]$TrustedJobSha256,
	[Parameter(Mandatory)][string]$MigrationIdentity,
	[Parameter(Mandatory)][string]$Confirmation
)

$ErrorActionPreference = 'Stop'
$jobQuery = '{id:id,location:location,environmentId:properties.environmentId,workloadProfileName:properties.workloadProfileName,identity:identity,configuration:properties.configuration,template:properties.template}'
$jobArguments = @('--resource-group', $ResourceGroup, '--name', $JobName)

function Invoke-CheckedCommand {
	param([string]$Program, [string[]]$Arguments)
	$result = & $Program @Arguments 2>$null
	if ($LASTEXITCODE -ne 0) { throw "$Program command failed; inspect the configuration before retrying." }
	return ($result -join "`n")
}

function Assert-GitHubGate {
	if ($env:GITHUB_REF -cne 'refs/heads/main' -or $env:GITHUB_SHA -cnotmatch '^[a-f0-9]{40}$' -or
		$TrustedRevision -cne $env:GITHUB_SHA -or $env:GITHUB_REPOSITORY -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$' -or
		$env:GITHUB_RUN_ID -cnotmatch '^[1-9][0-9]*$' -or $env:GITHUB_RUN_ATTEMPT -cne '1' -or
		$env:GITHUB_ACTOR -cnotmatch '^[A-Za-z0-9-]+$') {
		throw 'The run and trusted revision must identify the current main revision.'
	}
	$head = Invoke-CheckedCommand -Program gh -Arguments @('api', "repos/$env:GITHUB_REPOSITORY/git/ref/heads/main", '--jq', '.object.sha')
	if ($head -cne $env:GITHUB_SHA) { throw 'Main has moved; refusing to run an older migration.' }
	$environmentJson = Invoke-CheckedCommand -Program gh -Arguments @('api', "repos/$env:GITHUB_REPOSITORY/environments/development-migration")
	try { $environment = ConvertFrom-Json -InputObject $environmentJson } catch { throw 'GitHub returned an invalid environment response.' }
	$reviewers = @($environment.protection_rules | Where-Object { $_.type -ceq 'required_reviewers' } | ForEach-Object { $_.reviewers } | Where-Object {
		$_.type -ceq 'User' -and $_.reviewer.id -is [ValueType] -and $_.reviewer.id -gt 0
	})
	if ($reviewers.Count -eq 0 -or $environment.id -isnot [ValueType] -or $environment.id -le 0) {
		throw 'The migration environment must have an individually configured required reviewer.'
	}
	$approvalJson = Invoke-CheckedCommand -Program gh -Arguments @('api', "repos/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/approvals")
	try { $approvals = ConvertFrom-Json -InputObject $approvalJson } catch { throw 'GitHub returned an invalid approval response.' }
	$approved = $false
	foreach ($approval in $approvals) {
		if ($approval.state -ceq 'approved' -and $approval.user.login -and
			$approval.user.id -in @($reviewers.reviewer.id) -and
			@($approval.environments | Where-Object { $_.id -eq $environment.id -and $_.name -ceq 'development-migration' }).Count -gt 0) {
			$approved = $true
		}
	}
	if ($approvalJson.Trim() -notmatch '^\[' -or -not $approved) { throw 'A recorded approval by a configured reviewer is required for this run.' }
}

function Assert-Job {
	$json = Invoke-CheckedCommand az (@('containerapp', 'job', 'show') + $jobArguments + @('--query', $jobQuery, '--output', 'json', '--only-show-errors'))
	try { $job = ConvertFrom-Json -InputObject $json } catch { throw 'Azure returned an invalid job response.' }
	$canonical = $job | ConvertTo-Json -Depth 100 -Compress
	$hash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($canonical))).ToLowerInvariant()
	if ($hash -cne $TrustedJobSha256) { throw 'The migration job differs from the reviewed job configuration.' }
	$configuration = $job.configuration
	$containers = @($job.template.containers | Where-Object { $null -ne $_ })
	$identities = @($job.identity.userAssignedIdentities.PSObject.Properties.Name)
	$registries = @($configuration.registries | Where-Object { $null -ne $_ })
	$secrets = @($configuration.secrets | Where-Object { $null -ne $_ })
	if ($configuration.triggerType -cne 'Manual' -or $configuration.manualTriggerConfig.parallelism -ne 1 -or
		$configuration.manualTriggerConfig.replicaCompletionCount -ne 1 -or $configuration.replicaRetryLimit -ne 0 -or $configuration.replicaTimeout -ne 1800 -or
		$job.identity.type -cne 'UserAssigned' -or $identities.Count -ne 1 -or $identities[0] -ine $MigrationIdentity -or
		$registries.Count -ne 1 -or $registries[0].server -cne 'ghcr.io' -or
		[string]::IsNullOrWhiteSpace($registries[0].username) -or $registries[0].passwordSecretRef -cne 'registry-password' -or
		-not [string]::IsNullOrEmpty($registries[0].identity) -or
		$secrets.Count -ne 1 -or $secrets[0].name -cne 'registry-password' -or $secrets[0].identity -ine $MigrationIdentity -or
		$secrets[0].keyVaultUrl -cnotmatch '^https://[a-z0-9-]{3,24}\.vault\.azure\.net/secrets/[a-zA-Z0-9-]+/[a-fA-F0-9]{32}$' -or
		-not [string]::IsNullOrEmpty($secrets[0].value) -or
		$containers.Count -ne 1 -or $containers[0].name -cne 'migrate' -or $containers[0].image -cne $Image -or
		@($job.template.initContainers | Where-Object { $null -ne $_ }).Count -ne 0 -or
		@($containers[0].command | Where-Object { $null -ne $_ }).Count -ne 0 -or
		@($containers[0].args | Where-Object { $null -ne $_ }).Count -ne 0) {
		throw 'The migration job does not match the required timeout, manual, single-replica, no-retry, registry secret, identity and image invariants.'
	}
}

if ($Confirmation -cne 'APPLY') { throw 'Enter APPLY only after reviewing the migration and confirming a restorable backup.' }
if ($env:GITHUB_REPOSITORY -cnotmatch '^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$') {
	throw 'The GitHub repository must identify the owner of the migration image.'
}
$owner = $env:GITHUB_REPOSITORY.Split('/')[0].ToLowerInvariant()
$imagePattern = '^ghcr\.io/' + [regex]::Escape($owner) + '/billing-migrate@sha256:[a-f0-9]{64}$'
if ($Image -cnotmatch $imagePattern -or
	$Image -cne $TrustedImage -or $TrustedJobSha256 -cnotmatch '^[a-f0-9]{64}$' -or
	$MigrationIdentity -inotmatch '^/subscriptions/[^/]+/resourcegroups/[^/]+/providers/microsoft\.managedidentity/userassignedidentities/[^/]+$') {
	throw 'The independently trusted immutable GHCR image, job hash and migration identity are required.'
}
Assert-GitHubGate
$null = Invoke-CheckedCommand -Program gh -Arguments @(
	'attestation', 'verify', "oci://$Image",
	'--repo', $env:GITHUB_REPOSITORY,
	'--cert-identity', "https://github.com/$env:GITHUB_REPOSITORY/.github/workflows/publish-images.yml@refs/heads/main",
	'--source-digest', $TrustedRevision,
	'--source-ref', 'refs/heads/main',
	'--deny-self-hosted-runners'
)
Assert-Job
$executionJson = Invoke-CheckedCommand az (@('containerapp', 'job', 'execution', 'list') + $jobArguments + @('--output', 'json', '--only-show-errors'))
try { $executions = ConvertFrom-Json -InputObject $executionJson } catch { throw 'Azure returned an invalid execution list.' }
if ($executionJson.Trim() -notmatch '^\[' -or @($executions | Where-Object { $_.properties.status -cnotin @('Succeeded', 'Failed', 'Stopped') }).Count -ne 0) {
	throw 'Another migration execution may still be active; inspect it before proceeding.'
}
Assert-GitHubGate
Assert-Job
$execution = Invoke-CheckedCommand az (@('containerapp', 'job', 'start') + $jobArguments + @('--query', 'name', '--output', 'tsv', '--only-show-errors'))
if ($execution -cnotmatch '^[a-z0-9][a-z0-9-]*$') { throw 'Azure did not return a valid execution name; inspect the job before retrying.' }
$deadline = [DateTime]::UtcNow.AddMinutes(35)
do {
	$status = Invoke-CheckedCommand az (@('containerapp', 'job', 'execution', 'show') + $jobArguments + @('--job-execution-name', $execution, '--query', 'properties.status', '--output', 'tsv', '--only-show-errors'))
	if ($status -ceq 'Succeeded') {
		Write-Output "Migration execution $execution succeeded. Verify the database before updating the deployment baseline."
		return
	}
	if ($status -cnotin @('Running', 'Processing', 'Provisioning')) {
		throw "Migration execution $execution did not succeed; inspect it before retrying."
	}
	Start-Sleep -Seconds 10
} while ([DateTime]::UtcNow -lt $deadline)
throw "Migration execution $execution did not complete in time; inspect it before retrying."
