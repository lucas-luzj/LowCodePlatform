-- Migration: 020_computed_definition_snapshot.sql
-- Purpose: Persist immutable computed-field dependency artifacts with the exact published entity version.
-- Idempotent: Safe to execute repeatedly.

CREATE TABLE IF NOT EXISTS definition.computed_definition_snapshot (
    snapshot_id UUID PRIMARY KEY,
    definition_version_id UUID NOT NULL UNIQUE
        REFERENCES definition.definition_version(id) ON DELETE RESTRICT,
    schema_version VARCHAR(30) NOT NULL,
    snapshot_hash VARCHAR(128) NOT NULL,
    snapshot JSONB NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_computed_definition_snapshot_schema
        CHECK (schema_version = '1.0.0'),
    CONSTRAINT ck_computed_definition_snapshot_hash
        CHECK (snapshot_hash ~ '^sha256:[a-f0-9]{64}$'),
    CONSTRAINT ck_computed_definition_snapshot_object
        CHECK (jsonb_typeof(snapshot) = 'object')
);

CREATE OR REPLACE FUNCTION definition.validate_computed_definition_snapshot()
RETURNS TRIGGER AS $$
DECLARE
    v_application_code VARCHAR(150);
    v_definition_code VARCHAR(150);
    v_definition_type VARCHAR(50);
    v_version INTEGER;
    v_status VARCHAR(30);
    v_definition_schema_version VARCHAR(30);
    v_content_hash VARCHAR(128);
BEGIN
    SELECT a.application_code,
           d.definition_code,
           d.definition_type,
           dv.version,
           dv.status,
           dv.schema_version,
           dv.content_hash
      INTO v_application_code,
           v_definition_code,
           v_definition_type,
           v_version,
           v_status,
           v_definition_schema_version,
           v_content_hash
      FROM definition.definition_version dv
      JOIN definition.definition d ON d.id = dv.definition_id
      JOIN definition.application a ON a.id = d.application_id
     WHERE dv.id = NEW.definition_version_id;

    IF NOT FOUND
       OR v_definition_type IS DISTINCT FROM 'entity'
       OR v_status IS DISTINCT FROM 'published'
       OR NEW.snapshot->>'schema_version' IS DISTINCT FROM NEW.schema_version
       OR NEW.snapshot->>'snapshot_id' IS DISTINCT FROM NEW.snapshot_id::text
       OR NEW.snapshot->>'application_id' IS DISTINCT FROM v_application_code
       OR NEW.snapshot->>'entity_id' IS DISTINCT FROM v_definition_code
       OR (NEW.snapshot->>'definition_version')::INTEGER IS DISTINCT FROM v_version
       OR NEW.snapshot->>'definition_schema_version' IS DISTINCT FROM v_definition_schema_version
       OR NEW.snapshot->>'definition_content_hash' IS DISTINCT FROM v_content_hash THEN
        RAISE EXCEPTION 'Computed definition snapshot identity does not match its published entity version'
            USING ERRCODE = 'check_violation';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_computed_definition_snapshot_validate
    ON definition.computed_definition_snapshot;
CREATE TRIGGER trg_computed_definition_snapshot_validate
    BEFORE INSERT ON definition.computed_definition_snapshot
    FOR EACH ROW
    EXECUTE FUNCTION definition.validate_computed_definition_snapshot();

CREATE OR REPLACE FUNCTION definition.prevent_computed_definition_snapshot_mutation()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'Computed definition snapshots are immutable'
        USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_computed_definition_snapshot_immutable
    ON definition.computed_definition_snapshot;
CREATE TRIGGER trg_computed_definition_snapshot_immutable
    BEFORE UPDATE OR DELETE ON definition.computed_definition_snapshot
    FOR EACH ROW
    EXECUTE FUNCTION definition.prevent_computed_definition_snapshot_mutation();

CREATE INDEX IF NOT EXISTS ix_computed_definition_snapshot_version
    ON definition.computed_definition_snapshot (definition_version_id);
CREATE OR REPLACE FUNCTION definition.require_computed_snapshot_for_published_entity()
RETURNS TRIGGER AS $$
DECLARE
    v_has_computed_fields BOOLEAN;
    v_definition_type VARCHAR(50);
BEGIN
    SELECT d.definition_type
      INTO v_definition_type
      FROM definition.definition d
     WHERE d.id = NEW.definition_id;

    IF NEW.status IS DISTINCT FROM 'published'
       OR v_definition_type IS DISTINCT FROM 'entity'
       OR NEW.schema_version IS DISTINCT FROM '1.1.0' THEN
        RETURN NEW;
    END IF;

    SELECT EXISTS (
        SELECT 1
          FROM jsonb_array_elements(
              COALESCE(NEW.content #> '{content,fields}', '[]'::jsonb)
          ) AS fields(field_json)
         WHERE field_json ? 'computed'
    ) INTO v_has_computed_fields;

    IF v_has_computed_fields
       AND NOT EXISTS (
           SELECT 1
             FROM definition.computed_definition_snapshot snapshot
            WHERE snapshot.definition_version_id = NEW.id
       ) THEN
        RAISE EXCEPTION 'Published computed entity version requires an immutable computed-definition snapshot'
            USING ERRCODE = 'check_violation';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_definition_version_requires_computed_snapshot
    ON definition.definition_version;
CREATE CONSTRAINT TRIGGER trg_definition_version_requires_computed_snapshot
    AFTER INSERT OR UPDATE ON definition.definition_version
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW
    WHEN (NEW.status = 'published')
    EXECUTE FUNCTION definition.require_computed_snapshot_for_published_entity();
