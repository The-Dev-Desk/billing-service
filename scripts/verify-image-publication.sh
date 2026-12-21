#!/usr/bin/env bash
set -euo pipefail

if [[ "$CONFIRMATION" != PUBLISH ]]; then
	echo '::error::Enter PUBLISH to authorize image publication.'
	exit 1
fi
environment="$(gh api "repos/$GITHUB_REPOSITORY/environments/development-image-publish")"
if ! jq -e '.deployment_branch_policy.protected_branches == true and
	any(.protection_rules[]; .type == "required_reviewers" and .prevent_self_review == true and (.reviewers | length) > 0)' <<< "$environment" >/dev/null; then
	echo '::error::The image publication environment must restrict protected branches and require a non-self approval.'
	exit 1
fi
head="$(gh api "repos/$GITHUB_REPOSITORY/git/ref/heads/main" --jq '.object.sha')"
if [[ "$head" != "$GITHUB_SHA" || "$(git rev-parse HEAD)" != "$GITHUB_SHA" ]]; then
	echo '::error::The checked-out commit must be the current main head.'
	exit 1
fi
for workflow in ci.yml migration-image.yml terraform.yml; do
	passed="$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/$workflow/runs?head_sha=$GITHUB_SHA&event=push&per_page=100" --jq '[.workflow_runs[] | select(.head_branch == "main")][0] | .status == "completed" and .conclusion == "success"')"
	if [[ "$passed" != true ]]; then
		echo "::error::The latest main-branch $workflow run must have succeeded for this commit."
		exit 1
	fi
done
