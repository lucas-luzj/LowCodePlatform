-- Migration: 008_bc_fix_operation_idempotency.sql
-- Purpose: BC-FIX-001 operation idempotency scope (principal) + request fingerprint.
--          Adds scope/fingerprint columns to operation.idempotency_record, backfills legacy rows
--          from operation.execution, and replaces the global unique constraint with a
--          principal-scoped unique index.
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 006_operation_workflow_runtime.sql
-- Idempotent: safe to re-run without destroying existing structures or data.

ALTER TABLE operation.idempotency_record
    ADD COLUMN IF NOT EXISTS principal_id UUID,
    ADD COLUMN IF NOT EXISTS active_department_id UUID,
    ADD COLUMN IF NOT EXISTS target_record_id UUID,
    ADD COLUMN IF NOT EXISTS expected_version BIGINT,
    ADD COLUMN IF NOT EXISTS request_fingerprint VARCHAR(80);

-- Backfill legacy rows from the referenced execution. Only rows that have not been backfilled
-- yet (principal_id / request_fingerprint still NULL) are touched, so re-running the migration
-- never overwrites records written after the migration was first applied.
UPDATE operation.idempotency_record AS r
SET principal_id = e.principal_id,
    active_department_id = COALESCE(r.active_department_id, e.active_department_id),
    target_record_id = COALESCE(r.target_record_id, e.target_record_id),
    request_fingerprint = COALESCE(r.request_fingerprint, 'legacy:' || r.input_hash)
FROM operation.execution AS e
WHERE e.id = r.execution_id
  AND (r.principal_id IS NULL OR r.request_fingerprint IS NULL);

ALTER TABLE operation.idempotency_record
    ALTER COLUMN principal_id SET NOT NULL,
    ALTER COLUMN request_fingerprint SET NOT NULL;

ALTER TABLE operation.idempotency_record
    DROP CONSTRAINT IF EXISTS uq_operation_idempotency;

CREATE UNIQUE INDEX IF NOT EXISTS uq_operation_idempotency_principal
    ON operation.idempotency_record
        (application_id, operation_id, operation_version, principal_id, idempotency_key);

CREATE INDEX IF NOT EXISTS ix_operation_idempotency_principal
    ON operation.idempotency_record (principal_id, created_at DESC);
