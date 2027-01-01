-- Migration: 014_business_module_draft.sql
-- Purpose: Persist BusinessModule draft definitions with optimistic draft revision control.
-- Scope: REM-BDM-001 only. Publication jobs, activation pointers, upstream provisioning and
-- runtime resolution are intentionally not created by this migration.
-- Idempotent: Safe to execute multiple times.

CREATE SCHEMA IF NOT EXISTS business_module;

CREATE TABLE IF NOT EXISTS business_module.module (
    id UUID PRIMARY KEY,
    application_code VARCHAR(150) NOT NULL REFERENCES definition.application(application_code) ON DELETE RESTRICT,
    module_code VARCHAR(150) NOT NULL,
    current_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_business_module_identity UNIQUE (application_code, module_code),
    CONSTRAINT ck_business_module_current_version CHECK (current_version >= 1)
);

CREATE TABLE IF NOT EXISTS business_module.module_version (
    id UUID PRIMARY KEY,
    module_id UUID NOT NULL REFERENCES business_module.module(id) ON DELETE RESTRICT,
    module_version INTEGER NOT NULL,
    status VARCHAR(30) NOT NULL,
    draft_revision INTEGER NOT NULL,
    content JSONB NOT NULL,
    content_hash VARCHAR(71) NOT NULL,
    artifact_hash VARCHAR(71) NULL,
    publication_id UUID NULL,
    published_at TIMESTAMPTZ NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_business_module_version UNIQUE (module_id, module_version),
    CONSTRAINT ck_business_module_version_positive CHECK (module_version >= 1),
    CONSTRAINT ck_business_module_draft_revision CHECK (draft_revision >= 1),
    CONSTRAINT ck_business_module_version_status CHECK (status IN (
        'Draft', 'Validating', 'Compiling', 'Provisioning', 'Ready', 'Published',
        'ValidationFailed', 'CompilationFailed', 'ProvisioningFailed', 'PublicationFailed', 'Archived'
    )),
    CONSTRAINT ck_business_module_content_object CHECK (jsonb_typeof(content) = 'object'),
    CONSTRAINT ck_business_module_content_hash CHECK (content_hash ~ '^sha256:[a-f0-9]{64}$'),
    CONSTRAINT ck_business_module_artifact_hash CHECK (
        artifact_hash IS NULL OR artifact_hash ~ '^sha256:[a-f0-9]{64}$'
    ),
    CONSTRAINT ck_business_module_publication_fields CHECK (
        (status = 'Published' AND publication_id IS NOT NULL AND published_at IS NOT NULL AND artifact_hash IS NOT NULL)
        OR status <> 'Published'
    )
);

CREATE INDEX IF NOT EXISTS ix_business_module_version_status
    ON business_module.module_version (module_id, status, module_version DESC);

CREATE OR REPLACE FUNCTION business_module.prevent_published_version_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status IN ('Published', 'Archived') THEN
            RAISE EXCEPTION 'Published or archived BusinessModule versions are immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF OLD.status IN ('Published', 'Archived') THEN
        IF OLD.status = 'Published' AND NEW.status = 'Archived'
           AND NEW.id IS NOT DISTINCT FROM OLD.id
           AND NEW.module_id IS NOT DISTINCT FROM OLD.module_id
           AND NEW.module_version IS NOT DISTINCT FROM OLD.module_version
           AND NEW.draft_revision IS NOT DISTINCT FROM OLD.draft_revision
           AND NEW.content IS NOT DISTINCT FROM OLD.content
           AND NEW.content_hash IS NOT DISTINCT FROM OLD.content_hash
           AND NEW.artifact_hash IS NOT DISTINCT FROM OLD.artifact_hash
           AND NEW.publication_id IS NOT DISTINCT FROM OLD.publication_id
           AND NEW.published_at IS NOT DISTINCT FROM OLD.published_at
           AND NEW.created_at IS NOT DISTINCT FROM OLD.created_at THEN
            RETURN NEW;
        END IF;
        RAISE EXCEPTION 'Published or archived BusinessModule versions are immutable (id=%)', OLD.id
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_business_module_version_immutable ON business_module.module_version;
CREATE TRIGGER trg_business_module_version_immutable
    BEFORE UPDATE OR DELETE ON business_module.module_version
    FOR EACH ROW EXECUTE FUNCTION business_module.prevent_published_version_mutation();

CREATE OR REPLACE FUNCTION business_module.enforce_current_version_pointer()
RETURNS TRIGGER AS $$
DECLARE
    v_module_id UUID;
    v_current_version INTEGER;
    v_max_version INTEGER;
BEGIN
    IF TG_TABLE_NAME = 'module' THEN
        v_module_id := NEW.id;
        v_current_version := NEW.current_version;
    ELSIF TG_OP = 'DELETE' THEN
        v_module_id := OLD.module_id;
        SELECT current_version INTO v_current_version
        FROM business_module.module WHERE id = v_module_id;
        IF NOT FOUND THEN RETURN NULL; END IF;
    ELSE
        v_module_id := NEW.module_id;
        SELECT current_version INTO v_current_version
        FROM business_module.module WHERE id = v_module_id;
        IF NOT FOUND THEN RETURN NULL; END IF;
    END IF;

    SELECT MAX(module_version) INTO v_max_version
    FROM business_module.module_version WHERE module_id = v_module_id;

    IF v_max_version IS NULL OR v_current_version <> v_max_version THEN
        RAISE EXCEPTION 'BusinessModule current_version pointer is inconsistent (module=%)', v_module_id
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;
    RETURN NULL;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_business_module_current_version_module ON business_module.module;
CREATE CONSTRAINT TRIGGER trg_business_module_current_version_module
    AFTER INSERT OR UPDATE OF current_version ON business_module.module
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
    EXECUTE FUNCTION business_module.enforce_current_version_pointer();

DROP TRIGGER IF EXISTS trg_business_module_current_version_version ON business_module.module_version;
CREATE CONSTRAINT TRIGGER trg_business_module_current_version_version
    AFTER INSERT OR UPDATE OR DELETE ON business_module.module_version
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
    EXECUTE FUNCTION business_module.enforce_current_version_pointer();
