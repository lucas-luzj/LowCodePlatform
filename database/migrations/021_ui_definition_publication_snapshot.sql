-- Migration: 021_ui_definition_publication_snapshot.sql
-- Purpose: retain immutable, exact-revision UI Definition publication snapshots.
-- Idempotent: safe to re-run without modifying existing published artifacts.

CREATE TABLE IF NOT EXISTS ui.ui_definition_publication (
    id              UUID PRIMARY KEY,
    application_id  UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    page_id         VARCHAR(150) NOT NULL,
    revision        BIGINT NOT NULL,
    schema_version  VARCHAR(30) NOT NULL,
    content         JSONB NOT NULL,
    content_hash    VARCHAR(128) NOT NULL,
    published_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    published_by    UUID NULL,
    CONSTRAINT uq_ui_definition_publication_revision
        UNIQUE (application_id, page_id, revision),
    CONSTRAINT chk_ui_publication_page_id
        CHECK (page_id ~ '^[a-z][a-z0-9_]{0,149}$'),
    CONSTRAINT chk_ui_publication_revision
        CHECK (revision >= 1),
    CONSTRAINT chk_ui_publication_content_object
        CHECK (jsonb_typeof(content) = 'object'),
    CONSTRAINT chk_ui_publication_hash_format
        CHECK (content_hash LIKE 'sha256:%')
);

CREATE INDEX IF NOT EXISTS ix_ui_definition_publication_lookup
    ON ui.ui_definition_publication (application_id, page_id, revision DESC);

CREATE OR REPLACE FUNCTION ui.prevent_ui_definition_publication_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'Published UI definition snapshots are immutable';
END;
$$;

DROP TRIGGER IF EXISTS trg_ui_definition_publication_immutable
    ON ui.ui_definition_publication;

CREATE TRIGGER trg_ui_definition_publication_immutable
BEFORE UPDATE OR DELETE ON ui.ui_definition_publication
FOR EACH ROW
EXECUTE FUNCTION ui.prevent_ui_definition_publication_mutation();
