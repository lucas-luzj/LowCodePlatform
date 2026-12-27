-- Migration: 001_definition_schema.sql
-- Purpose: Create A-1 Definition Repository schema, tables, constraints, and immutability guard.
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Idempotent: Safe to execute multiple times on the same database.

CREATE SCHEMA IF NOT EXISTS definition;

-- 1. definition.application
CREATE TABLE IF NOT EXISTS definition.application (
    id UUID PRIMARY KEY,
    application_code VARCHAR(150) NOT NULL UNIQUE,
    display_name VARCHAR(200) NOT NULL,
    description TEXT NULL,
    status VARCHAR(30) NOT NULL DEFAULT 'active',
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by UUID NULL,
    modified_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID NULL,
    CONSTRAINT ck_application_status CHECK (status IN ('active', 'archived'))
);

-- 2. definition.definition
-- Note: current_version is a convenience pointer only.
-- The authoritative version source of truth is definition.definition_version.
CREATE TABLE IF NOT EXISTS definition.definition (
    id UUID PRIMARY KEY,
    application_id UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    definition_type VARCHAR(50) NOT NULL,
    definition_code VARCHAR(150) NOT NULL,
    current_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by UUID NULL,
    modified_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID NULL,
    CONSTRAINT uq_definition_app_type_code UNIQUE (application_id, definition_type, definition_code),
    CONSTRAINT ck_definition_type CHECK (definition_type IN ('application', 'entity', 'relationship')),
    CONSTRAINT ck_definition_current_version CHECK (current_version >= 1)
);

CREATE INDEX IF NOT EXISTS ix_definition_application_type
    ON definition.definition (application_id, definition_type);

-- 3. definition.definition_version
CREATE TABLE IF NOT EXISTS definition.definition_version (
    id UUID PRIMARY KEY,
    definition_id UUID NOT NULL REFERENCES definition.definition(id) ON DELETE RESTRICT,
    version INTEGER NOT NULL,
    schema_version VARCHAR(30) NOT NULL,
    status VARCHAR(30) NOT NULL,
    base_version INTEGER NULL,
    content JSONB NOT NULL,
    content_hash VARCHAR(128) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by UUID NULL,
    validated_at TIMESTAMPTZ NULL,
    published_at TIMESTAMPTZ NULL,
    CONSTRAINT uq_definition_version UNIQUE (definition_id, version),
    CONSTRAINT ck_definition_version_positive CHECK (version >= 1),
    CONSTRAINT ck_definition_version_base CHECK (
        (version = 1 AND base_version IS NULL) OR
        (version > 1 AND base_version IS NOT NULL AND base_version >= 1 AND base_version < version)
    ),
    CONSTRAINT ck_definition_version_status CHECK (status IN ('draft', 'validated', 'published', 'deprecated')),
    CONSTRAINT ck_definition_version_content_object CHECK (jsonb_typeof(content) = 'object'),
    CONSTRAINT ck_definition_version_hash_format CHECK (content_hash LIKE 'sha256:%')
);

CREATE INDEX IF NOT EXISTS ix_definition_version_status
    ON definition.definition_version (definition_id, status);

-- 4. Immutability guard: published versions cannot be modified in content/hash/version/schema_version,
--    and cannot be deleted. Only status transition published -> deprecated is allowed.
CREATE OR REPLACE FUNCTION definition.prevent_published_version_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status = 'published' OR OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Cannot delete published or deprecated definition version (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF OLD.status = 'published' THEN
            IF NEW.content IS DISTINCT FROM OLD.content
               OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
               OR NEW.schema_version IS DISTINCT FROM OLD.schema_version
               OR NEW.version IS DISTINCT FROM OLD.version
               OR NEW.base_version IS DISTINCT FROM OLD.base_version
               OR NEW.definition_id IS DISTINCT FROM OLD.definition_id THEN
                RAISE EXCEPTION 'Published definition version is immutable (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
            IF NEW.status NOT IN ('published', 'deprecated') THEN
                RAISE EXCEPTION 'Published definition version can only transition to deprecated (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
        END IF;

        IF OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Deprecated definition version is immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_definition_version_immutable ON definition.definition_version;
CREATE TRIGGER trg_definition_version_immutable
    BEFORE UPDATE OR DELETE ON definition.definition_version
    FOR EACH ROW
    EXECUTE FUNCTION definition.prevent_published_version_mutation();
