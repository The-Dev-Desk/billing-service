$ErrorActionPreference = 'Stop'
$global:root = Split-Path -Parent $PSScriptRoot
$env:GITHUB_REF = 'refs/heads/main'
$env:GITHUB_SHA = 'a' * 40
$env:GITHUB_REPOSITORY = 'example/billing'
$env:GITHUB_RUN_ID = '123'
$env:GITHUB_RUN_ATTEMPT = '1'
$env:GITHUB_ACTOR = 'requester'
$image = 'ghcr.io/example/billing-migrate@sha256:' + ('b' * 64)
$identity = '/subscriptions/sub/resourcegroups/rg/providers/microsoft.managedidentity/userassignedidentities/migrate'

function New-Job {
	return [ordered]@{
		id = '/subscriptions/sub/resourceGroups/rg/providers/Microsoft.App/jobs/migration'
		location = 'example'; environmentId = '/subscriptions/sub/resourceGroups/rg/providers/Microsoft.App/managedEnvironments/dev'; workloadProfileName = 'Consumption'
		identity = @{ type = 'UserAssigned'; userAssignedIdentities = @{ $identity = @{} } }
		configuration = @{
			triggerType = 'Manual'; manualTriggerConfig = @{ parallelism = 1; replicaCompletionCount = 1 }
			replicaRetryLimit = 0; replicaTimeout = 1800
			registries = @(@{ server = 'ghcr.io'; username = 'example'; passwordSecretRef = 'registry-password'; identity = '' })
			secrets = @(@{ name = 'registry-password'; identity = $identity; keyVaultUrl = 'https://example.vault.azure.net/secrets/ghcr-password/' + ('a' * 32) })
		}
		template = @{ containers = @(@{ name = 'migrate'; image = $image; command = @(); args = @() }); initContainers = @() }
	}
}
function Get-Hash($job) {
	$canonical = ($job | ConvertTo-Json -Depth 100 -Compress | ConvertFrom-Json | ConvertTo-Json -Depth 100 -Compress)
	return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($canonical))).ToLowerInvariant()
}
function gh {
	$global:LASTEXITCODE = 0
	if ($global:ghFail) { $global:LASTEXITCODE = 1; return }
	if ($args[0] -eq 'attestation') {
		$expected = @('attestation', 'verify', "oci://$($global:parameters.Image)", '--repo', $env:GITHUB_REPOSITORY,
			'--cert-identity', "https://github.com/$env:GITHUB_REPOSITORY/.github/workflows/publish-images.yml@refs/heads/main",
			'--source-digest', $global:parameters.TrustedRevision, '--source-ref', 'refs/heads/main', '--deny-self-hosted-runners')
		if (($args -join "`n") -cne ($expected -join "`n")) { throw 'Incorrect attestation verification arguments' }
		if ($global:attestationFail) { $global:LASTEXITCODE = 1 }
		return
	}
	if ($args[1] -like '*/git/ref/heads/main') {
		$global:headReads++
		if ($global:headReads -gt 1 -and $global:secondHead) { return $global:secondHead }
		return $global:head
	}
	if ($args[1] -like '*/actions/runs/*/approvals') { return $global:approvals }
	return $global:environment
}
function az {
	$global:LASTEXITCODE = 0
	$command = $args[0..2] -join ' '
	if ($global:azFailure -eq $command) { $global:LASTEXITCODE = 1; return }
	switch ($command) {
		'account show --output' { return $global:probeAccount }
		'rest --method get' {
			$expected = @('rest', '--method', 'get', '--url', "https://management.azure.com$($global:probeJobId)?api-version=2024-03-01",
				'--query', 'id', '--output', 'tsv', '--only-show-errors')
			if (($args -join "`n") -cne ($expected -join "`n")) { throw 'Unexpected probe request.' }
			$global:probeReads++
			return $global:probeResponse
		}
		'containerapp job show' {
			$queryIndex = [array]::IndexOf($args, '--query')
			$expectedQuery = '{id:id,location:location,environmentId:properties.environmentId,workloadProfileName:properties.workloadProfileName,identity:identity,configuration:properties.configuration,template:properties.template}'
			if ($queryIndex -lt 0 -or $args[$queryIndex + 1] -cne $expectedQuery) { throw 'The reviewed job query is incomplete.' }
			$global:showCount++
			if ($global:showCount -gt 1 -and $global:changedJob) { return ($global:changedJob | ConvertTo-Json -Depth 100 -Compress) }
			return ($global:job | ConvertTo-Json -Depth 100 -Compress)
		}
		'containerapp job execution' {
			if ($args[3] -eq 'list') { return $global:executions }
			if ($args[3] -eq 'show') {
				if ($args[([array]::IndexOf($args, '--job-execution-name') + 1)] -cne 'run-123') { throw 'Incorrect execution name' }
				if ($global:statusReads++ -eq 0 -and $global:firstStatus) { return $global:firstStatus }
				return $global:status
			}
		}
		'containerapp job start' {
			if (($args -join ' ') -cne 'containerapp job start --resource-group rg --name migration --query name --output tsv --only-show-errors') { throw 'Unexpected job start arguments' }
			$global:starts++
			return $global:executionName
		}
		default { throw "Unexpected az command $command" }
	}
}
function Start-Sleep { param($Seconds) }
function Reset-Scenario {
	$global:job = New-Job
	$global:changedJob = $null
	$global:showCount = 0
	$global:starts = 0
	$global:head = 'a' * 40
	$global:headReads = 0
	$global:secondHead = ''
	$global:environment = '{"id":99,"protection_rules":[{"type":"required_reviewers","reviewers":[{"type":"User","reviewer":{"id":42}}]}]}'
	$global:approvals = '[{"state":"approved","user":{"id":42,"login":"reviewer"},"environments":[{"id":99,"name":"development-migration"}]}]'
	$global:executions = '[]'
	$global:status = 'Succeeded'
	$global:firstStatus = ''
	$global:statusReads = 0
	$global:executionName = 'run-123'
	$global:ghFail = $false
	$global:attestationFail = $false
	$global:azFailure = ''
	$global:hashOverride = ''
	$env:GITHUB_REF = 'refs/heads/main'
	$env:GITHUB_REPOSITORY = 'Example/billing'
	$env:GITHUB_RUN_ATTEMPT = '1'
	$global:parameters = @{
		ResourceGroup = 'rg'; JobName = 'migration'; Image = $image; TrustedImage = $image
		TrustedRevision = ('a' * 40); MigrationIdentity = $identity; Confirmation = 'APPLY'
	}
}
function Test-Scenario($name, [bool]$shouldSucceed, [int]$expectedStarts, [scriptblock]$setup) {
	Reset-Scenario
	& $setup
	$global:parameters.TrustedJobSha256 = Get-Hash $global:job
	if ($global:hashOverride) { $global:parameters.TrustedJobSha256 = $global:hashOverride }
	$succeeded = $false
	$global:lastError = $null
	$scenarioParameters = $global:parameters
	try {
		& (Join-Path (Join-Path $global:root 'infra') 'run-dev-migration.ps1') @scenarioParameters | Out-Null
		$succeeded = $true
	} catch { $global:lastError = $_.Exception.Message }
	if ($succeeded -ne $shouldSucceed -or $global:starts -ne $expectedStarts) {
		throw "Scenario '$name' failed: succeeded=$succeeded starts=$global:starts error=$global:lastError"
	}
	Write-Output "PASS $name"
}

Test-Scenario 'approved success' $true 1 {}
Test-Scenario 'another repository owner' $true 1 {
	$env:GITHUB_REPOSITORY = 'Another-Owner/billing'
	$global:parameters.Image = $image.Replace('/example/', '/another-owner/')
	$global:parameters.TrustedImage = $global:parameters.Image
	$global:job.template.containers[0].image = $global:parameters.Image
}
Test-Scenario 'running then succeeded' $true 1 { $global:firstStatus = 'Running' }
Test-Scenario 'previous terminal executions' $true 1 { $global:executions = '[{"properties":{"status":"Failed"}},{"properties":{"status":"Succeeded"}}]' }
Test-Scenario 'confirmation required' $false 0 { $global:parameters.Confirmation = 'apply' }
Test-Scenario 'main only' $false 0 { $env:GITHUB_REF = 'refs/heads/feature' }
Test-Scenario 'main advanced' $false 0 { $global:head = 'c' * 40 }
Test-Scenario 'main advances before start' $false 0 { $global:secondHead = 'c' * 40 }
Test-Scenario 'wrong trusted revision' $false 0 { $global:parameters.TrustedRevision = 'c' * 40 }
Test-Scenario 'environment lacks reviewers' $false 0 { $global:environment = '{"protection_rules":[{"type":"required_reviewers","reviewers":[]}]}' }
Test-Scenario 'invalid reviewer entry' $false 0 { $global:environment = '{"protection_rules":[{"type":"required_reviewers","reviewers":[{"type":"User","reviewer":{}}]}]}' }
Test-Scenario 'malformed environment response' $false 0 { $global:environment = 'test-secret-invalid-json' }
if ($global:lastError -like '*test-secret-invalid-json*') { throw 'Response content leaked in an error.' }
if ($global:lastError -cne 'GitHub returned an invalid environment response.') { throw 'The malformed environment response did not produce the expected generic error.' }
Test-Scenario 'approval missing' $false 0 { $global:approvals = '[]' }
Test-Scenario 'approval rejected' $false 0 { $global:approvals = '[{"state":"rejected","user":{"id":42,"login":"reviewer"},"environments":[{"id":99,"name":"development-migration"}]}]' }
Test-Scenario 'unlisted approver' $false 0 { $global:approvals = '[{"state":"approved","user":{"id":43,"login":"other"},"environments":[{"id":99,"name":"development-migration"}]}]' }
Test-Scenario 'configured requester can approve' $true 1 { $global:approvals = '[{"state":"approved","user":{"id":42,"login":"requester"},"environments":[{"id":99,"name":"development-migration"}]}]' }
Test-Scenario 'unlisted requester cannot approve' $false 0 { $global:approvals = '[{"state":"approved","user":{"id":43,"login":"requester"},"environments":[{"id":99,"name":"development-migration"}]}]' }
Test-Scenario 'approval for another environment' $false 0 { $global:approvals = '[{"state":"approved","user":{"id":42,"login":"reviewer"},"environments":[{"id":100,"name":"development-migration"}]}]' }
Test-Scenario 'rerun rejected' $false 0 { $env:GITHUB_RUN_ATTEMPT = '2' }
Test-Scenario 'GitHub unavailable' $false 0 { $global:ghFail = $true }
Test-Scenario 'provenance verification fails' $false 0 { $global:attestationFail = $true }
Test-Scenario 'untrusted image' $false 0 { $global:parameters.TrustedImage = $image.Replace('b','c') }
Test-Scenario 'unreviewed job hash' $false 0 { $global:hashOverride = 'c' * 64 }
Test-Scenario 'mutable image' $false 0 { $global:parameters.Image = 'ghcr.io/example/billing-migrate:latest'; $global:parameters.TrustedImage = $global:parameters.Image }
Test-Scenario 'wrong image owner' $false 0 { $global:parameters.Image = $image.Replace('/example/', '/other/'); $global:parameters.TrustedImage = $global:parameters.Image }
Test-Scenario 'invalid repository' $false 0 { $env:GITHUB_REPOSITORY = 'example/other/repository' }
Test-Scenario 'wrong job image' $false 0 { $global:job.template.containers[0].image = 'ghcr.io/example/billing-migrate:latest' }
Test-Scenario 'nonmanual trigger' $false 0 { $global:job.configuration.triggerType = 'Schedule' }
Test-Scenario 'extra replica' $false 0 { $global:job.configuration.manualTriggerConfig.parallelism = 2 }
Test-Scenario 'extra completion' $false 0 { $global:job.configuration.manualTriggerConfig.replicaCompletionCount = 2 }
Test-Scenario 'retries enabled' $false 0 { $global:job.configuration.replicaRetryLimit = 1 }
Test-Scenario 'wrong timeout' $false 0 { $global:job.configuration.replicaTimeout = 3600 }
Test-Scenario 'extra job secret' $false 0 { $global:job.configuration.secrets += @{ name = 'unexpected' } }
Test-Scenario 'inline registry secret' $false 0 { $global:job.configuration.secrets[0].value = 'unexpected' }
Test-Scenario 'unversioned registry secret' $false 0 { $global:job.configuration.secrets[0].keyVaultUrl = 'https://example.vault.azure.net/secrets/ghcr-password' }
Test-Scenario 'registry secret identity mismatch' $false 0 { $global:job.configuration.secrets[0].identity += '-other' }
Test-Scenario 'wrong registry secret reference' $false 0 { $global:job.configuration.registries[0].passwordSecretRef = 'other' }
Test-Scenario 'missing registry username' $false 0 { $global:job.configuration.registries[0].username = '' }
Test-Scenario 'command override' $false 0 { $global:job.template.containers[0].command = @('sh') }
Test-Scenario 'argument override' $false 0 { $global:job.template.containers[0].args = @('other') }
Test-Scenario 'init container' $false 0 { $global:job.template.initContainers = @(@{ name = 'other' }) }
Test-Scenario 'additional container' $false 0 { $global:job.template.containers += @{ name = 'other'; image = $image } }
Test-Scenario 'wrong managed identity' $false 0 { $global:parameters.MigrationIdentity += '-other' }
Test-Scenario 'unexpected registry identity' $false 0 { $global:job.configuration.registries[0].identity = $identity }
Test-Scenario 'active execution' $false 0 { $global:executions = '[{"properties":{"status":"Running"}}]' }
Test-Scenario 'unknown execution state' $false 0 { $global:executions = '[{"properties":{"status":"Mystery"}}]' }
Test-Scenario 'malformed execution list' $false 0 { $global:executions = '{}' }
Test-Scenario 'job changed before start' $false 0 { $global:changedJob = New-Job; $global:changedJob.configuration.replicaRetryLimit = 1 }
Test-Scenario 'workload profile changed before start' $false 0 { $global:changedJob = New-Job; $global:changedJob.workloadProfileName = 'other' }
Test-Scenario 'Azure unavailable' $false 0 { $global:azFailure = 'containerapp job show' }
Test-Scenario 'missing execution name' $false 1 { $global:executionName = '' }
Test-Scenario 'execution failed' $false 1 { $global:status = 'Failed' }
Test-Scenario 'unknown execution result' $false 1 { $global:status = 'Mystery' }

function Test-StarterProbe($name, [bool]$shouldSucceed, [int]$expectedReads, [scriptblock]$setup) {
	Reset-Scenario
	$subscription = '11111111-2222-3333-4444-555555555555'
	$client = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'
	$global:probeJobId = "/subscriptions/$subscription/resourceGroups/rg/providers/Microsoft.App/jobs/migration"
	$global:probeResponse = $global:probeJobId
	$global:probeAccount = @{ id = $subscription; user = @{ type = 'servicePrincipal'; name = $client } } | ConvertTo-Json -Compress
	$global:probeReads = 0
	$parameters = @{ JobResourceId = $global:probeJobId; ExpectedClientId = $client; ExpectedSubscriptionId = $subscription }
	& $setup $parameters
	$succeeded = $false
	try {
		& (Join-Path (Join-Path $global:root 'infra') 'verify-dev-migration-starter.ps1') @parameters | Out-Null
		$succeeded = $true
	} catch { $global:lastError = $_.Exception.Message }
	if ($succeeded -ne $shouldSucceed -or $global:probeReads -ne $expectedReads -or $global:starts -ne 0) {
		throw "Probe '$name' failed: succeeded=$succeeded reads=$global:probeReads starts=$global:starts error=$global:lastError"
	}
	$global:LASTEXITCODE = 0
	Write-Output "PASS starter probe $name"
}

Test-StarterProbe 'approved read' $true 1 {}
Test-StarterProbe 'missing approval' $false 0 { $global:approvals = '[]' }
Test-StarterProbe 'wrong client' $false 0 { $global:probeAccount = '{"id":"11111111-2222-3333-4444-555555555555","user":{"type":"servicePrincipal","name":"ffffffff-bbbb-cccc-dddd-eeeeeeeeeeee"}}' }
Test-StarterProbe 'job subscription mismatch' $false 0 { param($p) $p.ExpectedSubscriptionId = 'ffffffff-2222-3333-4444-555555555555' }
Test-StarterProbe 'wrong account subscription' $false 0 { $global:probeAccount = '{"id":"ffffffff-2222-3333-4444-555555555555","user":{"type":"servicePrincipal","name":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}}' }
Test-StarterProbe 'unsafe job ID' $false 0 { param($p) $p.JobResourceId += '?other=1' }
Test-StarterProbe 'different returned job' $false 1 { $global:probeResponse += '-other' }
Test-StarterProbe 'Azure read fails' $false 0 { $global:azFailure = 'rest --method get' }
