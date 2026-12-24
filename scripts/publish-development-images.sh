#!/usr/bin/env bash
set -euo pipefail

head="$(gh api "repos/$GITHUB_REPOSITORY/git/ref/heads/main" --jq '.object.sha')"
if [[ "$head" != "$GITHUB_SHA" ]]; then
	echo '::error::Main moved during validation; run publication again for the current commit.'
	exit 1
fi
for name in api migrate; do
	expected_variable="${name^^}_IMAGE_ID"
	image_id="$(docker image inspect "billing-${name}:release" --format '{{.Id}}')"
	revision="$(docker image inspect "billing-${name}:release" --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}')"
	if [[ "$image_id" != "${!expected_variable}" || "$revision" != "$GITHUB_SHA" ]]; then
		echo "::error::The billing-${name} image changed after testing or has the wrong revision."
		exit 1
	fi
done
printf '%s' "$GH_TOKEN" | docker login ghcr.io --username "$GITHUB_ACTOR" --password-stdin
for name in api migrate; do
	image="ghcr.io/${GITHUB_REPOSITORY_OWNER,,}/billing-${name}"
	tag="${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}"
	docker tag "billing-${name}:release" "${image}:${tag}"
	output="$(docker push "${image}:${tag}")"
	printf '%s\n' "$output"
	digest="$(printf '%s\n' "$output" | awk -v tag="${tag}:" '$1 == tag && $2 == "digest:" && $4 == "size:" && NF == 5 && $5 ~ /^[0-9]+$/ { print $3 }')"
	if [[ ! "$digest" =~ ^sha256:[a-f0-9]{64}$ ]]; then
		echo "::error::Registry did not return a valid digest for billing-${name}."
		exit 1
	fi
	echo "- billing-${name}: \`${image}@${digest}\`" >> "$GITHUB_STEP_SUMMARY"
	output="$name"
	if [[ "$name" == migrate ]]; then output=migration; fi
	printf '%s_image=%s\n%s_digest=%s\n' "$output" "$image" "$output" "$digest" >> "$GITHUB_OUTPUT"
done
