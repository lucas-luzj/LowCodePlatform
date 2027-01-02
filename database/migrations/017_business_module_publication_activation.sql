-- Migration: 017_business_module_publication_activation.sql
-- Purpose: R2-DEC-08 immutable publication snapshots and independent activation pointers.
-- Idempotent: safe to re-run without changing existing publication data.


DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'uq_business_module_version_publication_id'
          AND conrelid = 'business_module.module_version'::regclass
    ) THEN
        ALTER TABLE business_module.module_version
            ADD CONSTRAINT uq_business_module_version_publication_id UNIQUE (publication_id);
    END IF;
END;
$$;

CREATE TABLE IF NOT EXISTS business_module.publication_snapshot (
    publication_id UUID PRIMARY KEY
        REFERENCES business_module.module_version(publication_id) ON DELETE RESTRICT,
    module_id UUID NOT NULL,
    module_version INTEGER NOT NULL,
    schema_version VARCHAR(32) NOT NULL,
    compiler_version VARCHAR(32) NOT NULL,
    content_hash VARCHAR(71) NOT NULL,
    artifact_hash VARCHAR(71) NOT NULL,
    snapshot JSONB NOT NULL,
    published_at TIMESTAMPTZ NOT NULL,
    published_by UUID NULL REFERENCES auth.principal(id) ON DELETE RESTRICT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_business_module_publication_module UNIQUE (module_id, publication_id),
    CONSTRAINT fk_business_module_publication_version
        FOREIGN KEY (module_id, module_version)
        REFERENCES business_module.module_version(module_id, module_version)
        ON DELETE RESTRICT,
    CONSTRAINT ck_business_module_publication_snapshot_object
        CHECK (jsonb_typeof(snapshot) = 'object'),
    CONSTRAINT ck_business_module_publication_hashes
        CHECK (
            content_hash ~ '^sha256:[a-f0-9]{64}$'
            AND artifact_hash ~ '^sha256:[a-f0-9]{64}$'
        )
);

CREATE INDEX IF NOT EXISTS ix_business_module_publication_history
    ON business_module.publication_snapshot (module_id, module_version DESC, published_at DESC);

CREATE OR REPLACE FUNCTION business_module.validate_publication_snapshot()
RETURNS TRIGGER AS $$
DECLARE
    v_application_code VARCHAR(150);
    v_module_code VARCHAR(150);
    v_status VARCHAR(30);
    v_publication_id UUID;
    v_content_hash VARCHAR(71);
    v_artifact_hash VARCHAR(71);
    v_published_at TIMESTAMPTZ;
BEGIN
    SELECT m.application_code, m.module_code, mv.status, mv.publication_id,
           mv.content_hash, mv.artifact_hash, mv.published_at
      INTO v_application_code, v_module_code, v_status, v_publication_id,
           v_content_hash, v_artifact_hash, v_published_at
    FROM business_module.module_version mv
    JOIN business_module.module m ON m.id = mv.module_id
    WHERE mv.module_id = NEW.module_id AND mv.module_version = NEW.module_version;

    IF NOT FOUND
       OR v_status <> 'Published'
       OR v_publication_id IS DISTINCT FROM NEW.publication_id
       OR v_content_hash IS DISTINCT FROM NEW.content_hash
       OR v_artifact_hash IS DISTINCT FROM NEW.artifact_hash
       OR v_published_at IS DISTINCT FROM NEW.published_at
       OR NEW.snapshot->>'schema_version' IS DISTINCT FROM NEW.schema_version
       OR NEW.snapshot->>'application_code' IS DISTINCT FROM v_application_code
       OR NEW.snapshot->>'module_code' IS DISTINCT FROM v_module_code
       OR NEW.snapshot->>'module_version' IS DISTINCT FROM NEW.module_version::text
       OR NEW.snapshot->>'content_hash' IS DISTINCT FROM NEW.content_hash THEN
        RAISE EXCEPTION 'BusinessModule publication snapshot does not match its published version (publication=%)', NEW.publication_id
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_business_module_publication_snapshot_validate ON business_module.publication_snapshot;
CREATE TRIGGER trg_business_module_publication_snapshot_validate
    BEFORE INSERT OR UPDATE ON business_module.publication_snapshot
    FOR EACH ROW EXECUTE FUNCTION business_module.validate_publication_snapshot();

CREATE OR REPLACE FUNCTION business_module.prevent_publication_snapshot_mutation()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'BusinessModule publication snapshots are immutable (publication=%)', OLD.publication_id
        USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_business_module_publication_snapshot_immutable ON business_module.publication_snapshot;
CREATE TRIGGER trg_business_module_publication_snapshot_immutable
    BEFORE UPDATE OR DELETE ON business_module.publication_snapshot
    FOR EACH ROW EXECUTE FUNCTION business_module.prevent_publication_snapshot_mutation();

CREATE TABLE IF NOT EXISTS business_module.activation_pointer (
    module_id UUID PRIMARY KEY REFERENCES business_module.module(id) ON DELETE RESTRICT,
    publication_id UUID NOT NULL,
    activation_revision BIGINT NOT NULL,
    activated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    activated_by UUID NULL REFERENCES auth.principal(id) ON DELETE RESTRICT,
    CONSTRAINT fk_business_module_activation_publication
        FOREIGN KEY (module_id, publication_id)
        REFERENCES business_module.publication_snapshot(module_id, publication_id)
        ON DELETE RESTRICT,
    CONSTRAINT ck_business_module_activation_revision CHECK (activation_revision >= 1)
);

CREATE OR REPLACE FUNCTION business_module.enforce_activation_revision()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'BusinessModule activation pointer cannot be deleted; update it to another publication instead'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF NEW.module_id IS DISTINCT FROM OLD.module_id
       OR NEW.activation_revision <> OLD.activation_revision + 1 THEN
        RAISE EXCEPTION 'BusinessModule activation revision must increase exactly by one and module identity is immutable'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_business_module_activation_revision ON business_module.activation_pointer;
CREATE TRIGGER trg_business_module_activation_revision
    BEFORE UPDATE OR DELETE ON business_module.activation_pointer
    FOR EACH ROW EXECUTE FUNCTION business_module.enforce_activation_revision();

