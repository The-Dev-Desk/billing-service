#!/usr/bin/env bash
set -euo pipefail
export MSYS_NO_PATHCONV=1

if (( $# != 1 )) || [[ -z "$1" ]]; then
	echo "Usage: $0 existing-image" >&2
	exit 2
fi
container="$(docker run --detach --publish 127.0.0.1::8080 --env ASPNETCORE_ENVIRONMENT=Production "$1")"
cleanup() {
	result=$?
	trap - EXIT
	if [[ "$result" -ne 0 ]]; then
		docker logs "$container" >&2 || echo 'Unable to retrieve container logs.' >&2
	fi
	if ! docker rm --force "$container" >/dev/null; then
		echo 'Unable to remove the test container.' >&2
		exit 1
	fi
	exit "$result"
}
trap cleanup EXIT
mapping="$(docker port "$container" 8080/tcp)"
if [[ ! "$mapping" =~ ^127\.0\.0\.1:[0-9]+$ ]]; then
	echo 'Unexpected container port mapping.' >&2
	exit 1
fi
port="${mapping##*:}"
base="http://127.0.0.1:${port}"
null_output=/dev/null
if [[ "$OSTYPE" == msys* ]]; then null_output=NUL; fi
health="$(curl --fail --silent --show-error --retry 30 --retry-all-errors --retry-delay 1 --retry-max-time 40 --output "$null_output" --write-out '%{http_code}' "$base/health")"
if [[ "$health" != 200 ]]; then
	echo "Health endpoint returned HTTP $health, not 200." >&2
	exit 1
fi
for path in /openapi/v1.json /v1/billing-accounts/00000000-0000-0000-0000-000000000001; do
	status="$(curl --silent --show-error --output "$null_output" --write-out '%{http_code}' "$base$path")"
	if [[ "$status" != 404 ]]; then
		echo "Development-only route $path returned HTTP $status, not 404." >&2
		exit 1
	fi
done
uid="$(docker exec "$container" id -u)"
if [[ ! "$uid" =~ ^[1-9][0-9]*$ ]]; then
	echo 'The container is not running as a non-root user.' >&2
	exit 1
fi
echo 'API image passed production-default smoke tests.'
