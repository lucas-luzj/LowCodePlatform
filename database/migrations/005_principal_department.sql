-- Migration: 005_principal_department.sql
-- Purpose: Multi-department membership, per-department role scoping, active department
--          validation support, and append-only audit trail (F9-REV-001 / F9-REV-005).
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18; uses NULLS NOT DISTINCT from PG 15+)
-- Prerequisite: 001_definition_schema.sql, 004_authorization_schema.sql
-- Idempotent: safe to re-run without destroying existing structures or data.

-- 1. auth.principal_department
-- Membership between a principal and a department with validity window and department-scoped
-- manager attribute (a time-bounded relationship fact, not a permanent user profile flag).
-- A user may belong to multiple departments; exactly one active membership may be primary and
-- serves as the default active department when a request does not select one explicitly.
CREATE TABLE IF NOT EXISTS auth.principal_department (
    principal_id  UUID NOT NULL REFERENCES auth.principal(id) ON DELETE CASCADE,
    department_id UUID NOT NULL REFERENCES auth.department(id) ON DELETE RESTRICT,
    is_primary    BOOLEAN NOT NULL DEFAULT FALSE,
    is_manager    BOOLEAN NOT NULL DEFAULT FALSE,
    is_active     BOOLEAN NOT NULL DEFAULT TRUE,
    valid_from    TIMESTAMPTZ NULL,
    valid_to      TIMESTAMPTZ NULL,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT pk_auth_principal_department PRIMARY KEY (principal_id, department_id),
    CONSTRAINT chk_auth_principal_department_validity CHECK (
        valid_from IS NULL OR valid_to IS NULL OR valid_to > valid_from
    )
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_auth_principal_department_primary
    ON auth.principal_department (principal_id)
    WHERE is_primary;

CREATE INDEX IF NOT EXISTS ix_auth_principal_department_department
    ON auth.principal_department (department_id);

-- 2. Backfill legacy auth.principal.department_id into the membership table.
-- Only principals without any membership row are backfilled, keeping the migration idempotent.
INSERT INTO auth.principal_department (principal_id, department_id, is_primary, is_manager, is_active)
SELECT p.id, p.department_id, TRUE, FALSE, TRUE
FROM auth.principal p
WHERE p.department_id IS NOT NULL
  AND NOT EXISTS (
      SELECT 1
      FROM auth.principal_department pd
      WHERE pd.principal_id = p.id
  )
ON CONFLICT (principal_id, department_id) DO NOTHING;

-- Legacy role assignments scoped to a department previously drove ManagedDepartmentIds.
-- Preserve that intent by marking the corresponding memberships as manager relationships.
UPDATE auth.principal_department pd
SET is_manager = TRUE
WHERE EXISTS (
    SELECT 1
    FROM auth.principal_role pr
    WHERE pr.principal_id = pd.principal_id
      AND pr.scope_department_id = pd.department_id
);

-- 3. Keep legacy auth.principal.department_id (deprecated compatibility column) in sync with
-- the primary membership so existing seed scripts and direct inserts keep working.
CREATE OR REPLACE FUNCTION auth.sync_legacy_principal_department()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.department_id IS NOT NULL THEN
        UPDATE auth.principal_department
        SET is_primary = FALSE
        WHERE principal_id = NEW.id
          AND department_id <> NEW.department_id
          AND is_primary;

        INSERT INTO auth.principal_department (principal_id, department_id, is_primary, is_active)
        VALUES (NEW.id, NEW.department_id, TRUE, TRUE)
        ON CONFLICT (principal_id, department_id)
        DO UPDATE SET is_primary = TRUE, is_active = TRUE;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_auth_principal_legacy_department ON auth.principal;
CREATE TRIGGER trg_auth_principal_legacy_department
    AFTER INSERT OR UPDATE OF department_id ON auth.principal
    FOR EACH ROW
    EXECUTE FUNCTION auth.sync_legacy_principal_department();

-- 4. auth.principal_role: allow the same role to be granted in multiple departments.
-- scope_department_id semantics:
--   NULL  -> global role assignment, effective in every active department context;
--   value -> role assignment effective only when ActiveDepartmentId equals that department.
-- The old primary key (principal_id, role_id) prevented multi-department role assignments.
ALTER TABLE auth.principal_role ADD COLUMN IF NOT EXISTS id UUID;
UPDATE auth.principal_role SET id = gen_random_uuid() WHERE id IS NULL;
ALTER TABLE auth.principal_role ALTER COLUMN id SET DEFAULT gen_random_uuid();
ALTER TABLE auth.principal_role ALTER COLUMN id SET NOT NULL;

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conrelid = 'auth.principal_role'::regclass
          AND conname = 'pk_auth_principal_role'
    ) THEN
        ALTER TABLE auth.principal_role DROP CONSTRAINT pk_auth_principal_role;
    END IF;

    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conrelid = 'auth.principal_role'::regclass
          AND conname = 'pk_auth_principal_role_id'
    ) THEN
        ALTER TABLE auth.principal_role ADD CONSTRAINT pk_auth_principal_role_id PRIMARY KEY (id);
    END IF;
END
$$;

CREATE UNIQUE INDEX IF NOT EXISTS uq_auth_principal_role_scope
    ON auth.principal_role (principal_id, role_id, scope_department_id) NULLS NOT DISTINCT;

CREATE INDEX IF NOT EXISTS ix_auth_principal_role_principal
    ON auth.principal_role (principal_id);

-- 5. Append-only audit trail. Every authenticated request records the server-validated
-- principal and active department context. Rows can never be updated or deleted.
CREATE TABLE IF NOT EXISTS auth.audit_event (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    occurred_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    principal_id        UUID NULL,
    active_department_id UUID NULL,
    action              VARCHAR(100) NOT NULL,
    resource_type       VARCHAR(100) NULL,
    resource_id         TEXT NULL,
    result              VARCHAR(100) NULL,
    correlation_id      VARCHAR(100) NULL,
    details             JSONB NOT NULL DEFAULT '{}'::jsonb,
    CONSTRAINT chk_auth_audit_event_details_object CHECK (jsonb_typeof(details) = 'object')
);

CREATE INDEX IF NOT EXISTS ix_auth_audit_event_occurred
    ON auth.audit_event (occurred_at);

CREATE INDEX IF NOT EXISTS ix_auth_audit_event_principal
    ON auth.audit_event (principal_id, occurred_at);

CREATE OR REPLACE FUNCTION auth.prevent_audit_event_mutation()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'auth.audit_event is append-only and cannot be modified or deleted'
        USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_auth_audit_event_append_only ON auth.audit_event;
CREATE TRIGGER trg_auth_audit_event_append_only
    BEFORE UPDATE OR DELETE ON auth.audit_event
    FOR EACH ROW
    EXECUTE FUNCTION auth.prevent_audit_event_mutation();
