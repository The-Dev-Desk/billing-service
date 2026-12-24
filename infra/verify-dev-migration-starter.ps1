param(
	[Parameter(Mandatory)][string]$JobResourceId,
	[Parameter(Mandatory)][string]$ExpectedClientId,
	[Parameter(Mandatory)][string]$ExpectedSubscriptionId
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dev-migration-gate.ps1')
$guid = '[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}'
$jobPattern = "^/subscriptions/($guid)/resourcegroups/[a-z0-9_.()-]+/providers/microsoft\.app/jobs/[a-z0-9-]+$"
$match = [regex]::Match($JobResourceId, $jobPattern, 'IgnoreCase')
if (-not $match.Success -or $ExpectedClientId -inotmatch "^$guid$" -or
	$ExpectedSubscriptionId -inotmatch "^$guid$" -or $match.Groups[1].Value -ine $ExpectedSubscriptionId) {
	throw 'A valid migration job and matching subscription and client IDs are required.'
}
Assert-GitHubGate -TrustedRevision $env:GITHUB_SHA
$accountJson = Invoke-CheckedCommand az @('account', 'show', '--output', 'json', '--only-show-errors')
try { $account = ConvertFrom-Json -InputObject $accountJson } catch { throw 'Azure returned an invalid account response.' }
if ($account.id -ine $ExpectedSubscriptionId -or $account.user.type -cne 'servicePrincipal' -or
	$account.user.name -ine $ExpectedClientId) {
	throw 'Azure authenticated a different subscription or service principal.'
}
$jobId = Invoke-CheckedCommand az @('rest', '--method', 'get', '--url',
	"https://management.azure.com${JobResourceId}?api-version=2024-03-01",
	'--query', 'id', '--output', 'tsv', '--only-show-errors')
if ($jobId -ine $JobResourceId) { throw 'Azure did not return the expected migration job.' }
Write-Output 'The dedicated migration starter authenticated and read the expected job; no job was started.'
