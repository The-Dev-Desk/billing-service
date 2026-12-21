#!/usr/bin/env bash
set -euo pipefail
export MSYS_NO_PATHCONV=1

# The script creates and removes only its own disposable Docker resources.
suffix="${RANDOM}-${RANDOM}-$$"
if (( $# > 1 )); then
	echo "Usage: $0 [existing-image]" >&2
	exit 2
fi
image="${1:-billing-migration-smoke:${suffix}}"
owned_image=false
network_id=""
sql_id=""
log_file="$(mktemp)"

cleanup() {
	if [[ -n "$sql_id" ]]; then docker rm -f "$sql_id" >/dev/null; fi
	if [[ -n "$network_id" ]]; then docker network rm "$network_id" >/dev/null; fi
	if [[ "$owned_image" == true ]]; then docker image rm "$image" >/dev/null 2>&1 || true; fi
	rm -f "$log_file"
}
trap cleanup EXIT

if (( $# == 0 )); then
	owned_image=true
	docker build -f infra/Dockerfile.migrate -t "$image" .
else
	docker image inspect "$image" >/dev/null
fi

uid="$(docker run --rm --entrypoint id "$image" -u)"
if [[ ! "$uid" =~ ^[1-9][0-9]*$ ]]; then
	echo "Migration image must run as a non-root user." >&2
	exit 1
fi

if docker run --rm "$image" >"$log_file" 2>&1; then
	echo "Migration unexpectedly succeeded without a connection." >&2
	exit 1
fi
if ! grep -q 'Set BILLING_MIGRATIONS_CONNECTION' "$log_file"; then
	echo "Migration did not report the missing connection as expected." >&2
	cat "$log_file" >&2
	exit 1
fi

network_id="$(docker network create "billing-migration-${suffix}")"
export MSSQL_SA_PASSWORD="Test-A1!$(openssl rand -hex 16)"
export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"
sql_id="$(docker run -d --network "$network_id" --network-alias sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD 'mcr.microsoft.com/mssql/server:2022-latest@sha256:aa8b3d8c1fcfbc2613c30c9f47df4cdb83cca7d1af3793809be23d9268dc8aff')"

ready=false
for _ in {1..60}; do
	if docker exec -e SQLCMDPASSWORD "$sql_id" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -Q 'SELECT 1' >/dev/null 2>&1; then
		ready=true
		break
	fi
	sleep 2
done
if [[ "$ready" != true ]]; then
	echo "Disposable SQL Server did not become ready." >&2
	exit 1
fi

export BILLING_MIGRATIONS_CONNECTION="Server=sql,1433;Database=BillingMigrationSmoke;User Id=sa;Password=${MSSQL_SA_PASSWORD};Encrypt=True;TrustServerCertificate=True;Connect Timeout=10"
docker run --rm --network "$network_id" -e BILLING_MIGRATIONS_CONNECTION "$image"

query="SET NOCOUNT ON; IF OBJECT_ID(N'dbo.BillingAccounts', N'U') IS NULL OR OBJECT_ID(N'dbo.StripeWebhookRecoveryAudits', N'U') IS NULL OR NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261221030804_InitialBilling') OR NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261221081549_BindSeatMembership') OR NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261221083334_FenceSeatReconciliation') OR NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261221093140_IndexStripeRequestCorrelation') OR NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261221095309_AddWebhookRecoveryAudit') OR COL_LENGTH(N'dbo.SeatAssignments', N'MembershipId') IS NULL OR ISNULL(COL_LENGTH(N'dbo.SeatAssignments', N'Version'), 0) <> 8 OR COL_LENGTH(N'dbo.StripeWebhookEvents', N'RequestIdempotencyKey') IS NULL OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.StripeWebhookEvents') AND name = N'IX_StripeWebhookEvents_EventType_RequestIdempotencyKey') THROW 50000, 'Expected Billing migrations were not applied.', 1; SELECT COUNT(*) FROM dbo.__EFMigrationsHistory;"
count_before="$(docker exec -e SQLCMDPASSWORD "$sql_id" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -h -1 -W -d BillingMigrationSmoke -Q "$query" | tr -d '[:space:]')"
docker run --rm --network "$network_id" -e BILLING_MIGRATIONS_CONNECTION "$image"
count_after="$(docker exec -e SQLCMDPASSWORD "$sql_id" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -h -1 -W -d BillingMigrationSmoke -Q "$query" | tr -d '[:space:]')"
if [[ ! "$count_before" =~ ^[1-9][0-9]*$ || "$count_before" != "$count_after" ]]; then
	echo "Migration history was missing or changed on an identical retry." >&2
	exit 1
fi
echo "Migration bundle applied the expected schema and safely reran."
