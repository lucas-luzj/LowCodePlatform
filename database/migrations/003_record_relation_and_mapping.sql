-- Migration: 003_record_relation_and_mapping.sql
-- Purpose: Create A-2 record_relation (many-to-many), storage_mapping (immutable compiled artifact),
--          and storage_index (controlled index plan & status tracking) tables (DOC-020).
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 001_definition_schema.sql, 002_business_record.sql
-- Idempotent: Safe to execute multiple times on the same database.

-- 1. business.storage_mapping
-- Pure compiled artifact binding an Entity Definition version to physical storage strategy.
-- Immutable once persisted; only status transition active -> deprecated is allowed.
CREATE TABLE IF NOT EXISTS business.storage_mapping (
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    entity_id UUID NOT NULL REFERENCES definition.definition(id) ON DELETE RESTRICT,

    definition_version INTEGER NOT NULL,
    mapping_version INTEGER NOT NULL,
    mapping_schema_version VARCHAR(30) NOT NULL,
    compiler_version VARCHAR(50) NOT NULL,
    status VARCHAR(30) NOT NULL DEFAULT 'active',

    mapping_hash VARCHAR(128) NOT NULL,
    content JSONB NOT NULL,

    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by UUID NOT NULL,

    CONSTRAINT uq_storage_mapping_entity_mapping_ver
        UNIQUE (application_id, entity_id, mapping_version),

    CONSTRAINT uq_storage_mapping_entity_def_ver
        UNIQUE (application_id, entity_id, definition_version),

    CONSTRAINT ck_storage_mapping_def_version
        CHECK (definition_version >= 1),

    CONSTRAINT ck_storage_mapping_version
        CHECK (mapping_version >= 1),

    CONSTRAINT ck_storage_mapping_status
        CHECK (status IN ('active', 'deprecated')),

    CONSTRAINT ck_storage_mapping_content_object
        CHECK (jsonb_typeof(content) = 'object'),

    CONSTRAINT ck_storage_mapping_hash_format
        CHECK (mapping_hash LIKE 'sha256:%')
);

CREATE INDEX IF NOT EXISTS ix_storage_mapping_entity_status
    ON business.storage_mapping (application_id, entity_id, status);

-- Immutability guard for business.storage_mapping
CREATE OR REPLACE FUNCTION business.prevent_storage_mapping_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Storage mapping is immutable and cannot be deleted (id=%)', OLD.id
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF NEW.application_id IS DISTINCT FROM OLD.application_id
           OR NEW.entity_id IS DISTINCT FROM OLD.entity_id
           OR NEW.definition_version IS DISTINCT FROM OLD.definition_version
           OR NEW.mapping_version IS DISTINCT FROM OLD.mapping_version
           OR NEW.mapping_schema_version IS DISTINCT FROM OLD.mapping_schema_version
           OR NEW.compiler_version IS DISTINCT FROM OLD.compiler_version
           OR NEW.mapping_hash IS DISTINCT FROM OLD.mapping_hash
           OR NEW.content IS DISTINCT FROM OLD.content
           OR NEW.created_at IS DISTINCT FROM OLD.created_at
           OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
            RAISE EXCEPTION 'Storage mapping content is immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF OLD.status = 'deprecated' AND NEW.status IS DISTINCT FROM OLD.status THEN
            RAISE EXCEPTION 'Deprecated storage mapping cannot change status (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_storage_mapping_immutable ON business.storage_mapping;
CREATE TRIGGER trg_storage_mapping_immutable
    BEFORE UPDATE OR DELETE ON business.storage_mapping
    FOR EACH ROW
    EXECUTE FUNCTION business.prevent_storage_mapping_mutation();

-- 2. business.record_relation
-- Source of truth for many_to_many relationships ONLY.
-- one_to_one / one_to_many / many_to_one use the target entity's reference field in business_record.data
-- as the single source of truth (never duplicated into record_relation).
CREATE TABLE IF NOT EXISTS business.record_relation (
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    relationship_id UUID NOT NULL REFERENCES definition.definition(id) ON DELETE RESTRICT,

    source_record_id UUID NOT NULL REFERENCES business.business_record(id) ON DELETE RESTRICT,
    target_record_id UUID NOT NULL REFERENCES business.business_record(id) ON DELETE RESTRICT,

    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by UUID NOT NULL,

    CONSTRAINT uq_record_relation
        UNIQUE (relationship_id, source_record_id, target_record_id)
);

CREATE INDEX IF NOT EXISTS ix_record_relation_app_rel_source
    ON business.record_relation (application_id, relationship_id, source_record_id);

CREATE INDEX IF NOT EXISTS ix_record_relation_app_rel_target
    ON business.record_relation (application_id, relationship_id, target_record_id);

-- 3. business.storage_index
-- Controlled index plan and execution status registry for JSONB expression indexes.
CREATE TABLE IF NOT EXISTS business.storage_index (
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    entity_id UUID NOT NULL REFERENCES definition.definition(id) ON DELETE RESTRICT,
    mapping_id UUID NOT NULL REFERENCES business.storage_mapping(id) ON DELETE RESTRICT,

    index_key VARCHAR(150) NOT NULL,
    index_name VARCHAR(63) NOT NULL,
    field_ids JSONB NOT NULL,
    index_type VARCHAR(20) NOT NULL DEFAULT 'btree',
    is_unique BOOLEAN NOT NULL DEFAULT FALSE,

    status VARCHAR(30) NOT NULL DEFAULT 'pending',
    diagnostic_code VARCHAR(100) NULL,
    diagnostic_message TEXT NULL,

    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    applied_at TIMESTAMPTZ NULL,

    CONSTRAINT uq_storage_index_entity_key
        UNIQUE (application_id, entity_id, index_key),

    CONSTRAINT uq_storage_index_pg_name
        UNIQUE (index_name),

    CONSTRAINT ck_storage_index_type
        CHECK (index_type IN ('btree')),

    CONSTRAINT ck_storage_index_status
        CHECK (status IN ('pending', 'active', 'failed', 'dropped')),

    CONSTRAINT ck_storage_index_fields_array
        CHECK (jsonb_typeof(field_ids) = 'array' AND jsonb_array_length(field_ids) >= 1),

    CONSTRAINT ck_storage_index_name_safe
        CHECK (index_name ~ '^[a-z][a-z0-9_]{0,62}$')
);

CREATE INDEX IF NOT EXISTS ix_storage_index_entity_status
    ON business.storage_index (application_id, entity_id, status);
