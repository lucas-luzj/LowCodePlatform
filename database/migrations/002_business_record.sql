-- Migration: 002_business_record.sql
-- Purpose: Create A-2 business schema and shared business.business_record table (DOC-020).
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 001_definition_schema.sql
-- Idempotent: Safe to execute multiple times on the same database.

CREATE SCHEMA IF NOT EXISTS business;

-- Shared dynamic business record table:
-- Fixed relational system columns + JSONB business payload + soft delete + version binding.
CREATE TABLE IF NOT EXISTS business.business_record (
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    entity_id UUID NOT NULL REFERENCES definition.definition(id) ON DELETE RESTRICT,

    definition_version INTEGER NOT NULL,
    mapping_version INTEGER NOT NULL,

    owner_department_id UUID NULL,
    owner_user_id UUID NULL,

    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),

    modified_by UUID NOT NULL,
    modified_at TIMESTAMPTZ NOT NULL DEFAULT now(),

    deleted_at TIMESTAMPTZ NULL,
    deleted_by UUID NULL,

    version BIGINT NOT NULL DEFAULT 1,

    data JSONB NOT NULL DEFAULT '{}'::jsonb,

    CONSTRAINT ck_business_record_version
        CHECK (version >= 1),

    CONSTRAINT ck_business_record_definition_version
        CHECK (definition_version >= 1),

    CONSTRAINT ck_business_record_mapping_version
        CHECK (mapping_version >= 1),

    CONSTRAINT ck_business_record_data_object
        CHECK (jsonb_typeof(data) = 'object'),

    CONSTRAINT ck_business_record_soft_delete_pair
        CHECK (
            (deleted_at IS NULL AND deleted_by IS NULL) OR
            (deleted_at IS NOT NULL AND deleted_by IS NOT NULL)
        )
);

-- Lookup active records by application & entity
CREATE INDEX IF NOT EXISTS ix_business_record_application_entity
    ON business.business_record (application_id, entity_id)
    WHERE deleted_at IS NULL;

-- Ownership indexes reserved for future A-3 authorization runtime
CREATE INDEX IF NOT EXISTS ix_business_record_owner_department
    ON business.business_record (application_id, entity_id, owner_department_id)
    WHERE deleted_at IS NULL;

CREATE INDEX IF NOT EXISTS ix_business_record_owner_user
    ON business.business_record (application_id, entity_id, owner_user_id)
    WHERE deleted_at IS NULL;

-- Definition/mapping version lookup for compatibility checks
CREATE INDEX IF NOT EXISTS ix_business_record_entity_def_version
    ON business.business_record (application_id, entity_id, definition_version);
