function Invoke-CheckedCommand {
	param([string]$Program, [string[]]$Arguments)
	$result = & $Program @Arguments 2>$null
	if ($LASTEXITCODE -ne 0) { throw "$Program command failed; inspect the configuration before retrying." }
	return ($result -join "`n")
}

function Assert-GitHubGate {
	param([string]$TrustedRevision)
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
