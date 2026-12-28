-- Migration: 007_ui_definition.sql
-- Purpose: Phase C UI Definition persistence with revision-based optimistic concurrency.
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 001_definition_schema.sql
-- Idempotent: safe to re-run without destroying existing structures or data.

CREATE SCHEMA IF NOT EXISTS ui;

CREATE TABLE IF NOT EXISTS ui.ui_definition (
    id              UUID PRIMARY KEY,
    application_id  UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    page_id         VARCHAR(150) NOT NULL,
    revision        BIGINT NOT NULL DEFAULT 1,
    status          VARCHAR(30) NOT NULL DEFAULT 'draft',
    schema_version  VARCHAR(30) NOT NULL DEFAULT '1.0.0',
    content         JSONB NOT NULL,
    content_hash    VARCHAR(128) NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by      UUID NULL,
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by      UUID NULL,
    CONSTRAINT uq_ui_definition_app_page UNIQUE (application_id, page_id),
    CONSTRAINT chk_ui_page_id_format CHECK (page_id ~ '^[a-z][a-z0-9_]{0,149}$'),
    CONSTRAINT chk_ui_revision_positive CHECK (revision >= 1),
    CONSTRAINT chk_ui_status CHECK (status IN ('draft', 'published', 'archived')),
    CONSTRAINT chk_ui_content_object CHECK (jsonb_typeof(content) = 'object'),
    CONSTRAINT chk_ui_hash_format CHECK (content_hash LIKE 'sha256:%')
);

CREATE INDEX IF NOT EXISTS ix_ui_definition_app
    ON ui.ui_definition (application_id, page_id);
