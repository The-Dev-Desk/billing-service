#!/usr/bin/env bash
set -euo pipefail

command -v jq >/dev/null
temp="$(mktemp -d)"
trap 'rm -f "$temp/log" "$temp/summary" "$temp/output"; rmdir "$temp"' EXIT
export MOCK_LOG="$temp/log" GITHUB_STEP_SUMMARY="$temp/summary" GITHUB_OUTPUT="$temp/output"
: > "$MOCK_LOG"
: > "$GITHUB_STEP_SUMMARY"
: > "$GITHUB_OUTPUT"
export GITHUB_REPOSITORY='example/billing' GITHUB_REPOSITORY_OWNER='Example' GITHUB_ACTOR='tester'
export GITHUB_SHA='0123456789abcdef0123456789abcdef01234567' GITHUB_RUN_ID=123 GITHUB_RUN_ATTEMPT=1 GH_TOKEN='test-token'
export API_IMAGE_ID='sha256:api' MIGRATE_IMAGE_ID='sha256:migrate' CONFIRMATION=PUBLISH
export MOCK_HEAD="$GITHUB_SHA" MOCK_CHECKOUT="$GITHUB_SHA" MOCK_FAILED_WORKFLOW='' MOCK_PENDING_WORKFLOW='' MOCK_MISSING_WORKFLOW=''
export MOCK_BAD_IMAGE='' MOCK_BAD_REVISION='' MOCK_BAD_DIGEST='' MOCK_GH_FAILURE=''
export MOCK_ENVIRONMENT='{"deployment_branch_policy":{"protected_branches":true},"protection_rules":[{"type":"required_reviewers","prevent_self_review":true,"reviewers":[{"id":1}]}]}'

gh() {
	if [[ -n "$MOCK_GH_FAILURE" && "$*" == *"$MOCK_GH_FAILURE"* ]]; then return 1; fi
	case "$*" in
		*environments/development-image-publish*) printf '%s\n' "$MOCK_ENVIRONMENT" ;;
		*git/ref/heads/main*) printf '{"object":{"sha":"%s"}}\n' "$MOCK_HEAD" | jq -r "$4" ;;
		*actions/workflows/*)
			if [[ -n "$MOCK_MISSING_WORKFLOW" && "$*" == *"$MOCK_MISSING_WORKFLOW"* ]]; then
				echo '{"workflow_runs":[]}' | jq -r "$4"
			else
				status=completed
				conclusion=success
				if [[ -n "$MOCK_FAILED_WORKFLOW" && "$*" == *"$MOCK_FAILED_WORKFLOW"* ]]; then conclusion=failure; fi
				if [[ -n "$MOCK_PENDING_WORKFLOW" && "$*" == *"$MOCK_PENDING_WORKFLOW"* ]]; then status=in_progress; fi
				printf '{"workflow_runs":[{"head_branch":"other","status":"completed","conclusion":"success"},{"head_branch":"main","status":"%s","conclusion":"%s"},{"head_branch":"main","status":"completed","conclusion":"success"}]}\n' "$status" "$conclusion" | jq -r "$4"
			fi ;;
		*) echo 'Unexpected gh invocation.' >&2; return 1 ;;
	esac
}
git() {
	if [[ "$*" != 'rev-parse HEAD' ]]; then echo 'Unexpected git invocation.' >&2; return 1; fi
	printf '%s\n' "$MOCK_CHECKOUT"
}
docker() {
	printf '%s\n' "$1" >> "$MOCK_LOG"
	case "$1" in
		image)
			if [[ "$2" != inspect ]]; then return 1; fi
			name="${3#billing-}"
			name="${name%:release}"
			if [[ "$5" == *'.Id'* ]]; then
				if [[ "$MOCK_BAD_IMAGE" == "$name" ]]; then echo changed; else echo "sha256:$name"; fi
			else
				if [[ "$MOCK_BAD_REVISION" == "$name" ]]; then echo changed; else echo "$GITHUB_SHA"; fi
			fi ;;
		login) cat >/dev/null ;;
		tag) ;;
		push)
			if [[ "$MOCK_BAD_DIGEST" == true ]]; then
				printf '%s: digest: invalid size: 123\n' "${2##*:}"
			else
				digest_number=2
				if [[ "$2" == */billing-api:* ]]; then digest_number=1; fi
				printf '%s: digest: sha256:%064d size: 123\n' "${2##*:}" "$digest_number"
			fi ;;
		*) echo 'Unexpected docker invocation.' >&2; return 1 ;;
	esac
}
export -f gh git docker

expect_failure() {
	if "$@" >/dev/null 2>&1; then
		echo 'A publication guard unexpectedly accepted an invalid state.' >&2
		exit 1
	fi
}

expect_failure env CONFIRMATION=no bash scripts/verify-image-publication.sh
expect_failure env MOCK_ENVIRONMENT='{"deployment_branch_policy":{"protected_branches":false},"protection_rules":[]}' bash scripts/verify-image-publication.sh
env MOCK_ENVIRONMENT='{"deployment_branch_policy":{"protected_branches":true},"protection_rules":[{"type":"required_reviewers","prevent_self_review":false,"reviewers":[{"id":1}]}]}' bash scripts/verify-image-publication.sh
expect_failure env MOCK_ENVIRONMENT='{"deployment_branch_policy":{"protected_branches":false},"protection_rules":[{"type":"required_reviewers","reviewers":[{"id":1}]}]}' bash scripts/verify-image-publication.sh
expect_failure env MOCK_ENVIRONMENT='{"deployment_branch_policy":{"protected_branches":true},"protection_rules":[{"type":"required_reviewers","prevent_self_review":true,"reviewers":[]}]}' bash scripts/verify-image-publication.sh
expect_failure env MOCK_HEAD=changed bash scripts/verify-image-publication.sh
expect_failure env MOCK_CHECKOUT=changed bash scripts/verify-image-publication.sh
expect_failure env MOCK_GH_FAILURE=environments bash scripts/verify-image-publication.sh
for workflow in ci.yml migration-image.yml terraform.yml; do
	expect_failure env MOCK_FAILED_WORKFLOW="$workflow" bash scripts/verify-image-publication.sh
	expect_failure env MOCK_PENDING_WORKFLOW="$workflow" bash scripts/verify-image-publication.sh
	expect_failure env MOCK_MISSING_WORKFLOW="$workflow" bash scripts/verify-image-publication.sh
done
bash scripts/verify-image-publication.sh

expect_failure env MOCK_HEAD=changed bash scripts/publish-development-images.sh
expect_failure env MOCK_BAD_IMAGE=migrate bash scripts/publish-development-images.sh
expect_failure env MOCK_BAD_REVISION=api bash scripts/publish-development-images.sh
if grep -q '^\(login\|push\|tag\)$' "$MOCK_LOG"; then
	echo 'An invalid publication state reached the registry.' >&2
	exit 1
fi
bash scripts/publish-development-images.sh >/dev/null
if [[ "$(grep -c '^push$' "$MOCK_LOG")" != 2 ]] || [[ "$(wc -l < "$GITHUB_STEP_SUMMARY" | tr -d '[:space:]')" != 2 ]]; then
	echo 'Valid publication did not produce both immutable image references.' >&2
	exit 1
fi
grep -q 'ghcr.io/example/billing-api@sha256:' "$GITHUB_STEP_SUMMARY"
grep -q 'ghcr.io/example/billing-migrate@sha256:' "$GITHUB_STEP_SUMMARY"
grep -qx 'api_image=ghcr.io/example/billing-api' "$GITHUB_OUTPUT"
grep -qx "api_digest=sha256:$(printf '%064d' 1)" "$GITHUB_OUTPUT"
grep -qx 'migration_image=ghcr.io/example/billing-migrate' "$GITHUB_OUTPUT"
grep -qx "migration_digest=sha256:$(printf '%064d' 2)" "$GITHUB_OUTPUT"
expect_failure env MOCK_BAD_DIGEST=true bash scripts/publish-development-images.sh
echo 'Image publication guards passed without contacting a registry.'
