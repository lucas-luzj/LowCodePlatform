-- Migration: 011_a3_resource_authorization.sql
-- Purpose: Unified resource authorization policy and revision tables (A3-RESOURCE-AUTH-SPEC-001).
-- Target: PostgreSQL 16+ (tested on PG 18; uses NULLS NOT DISTINCT from PG 15+)
-- Prerequisites: 001_definition_schema.sql, 004_authorization_schema.sql
-- Idempotent: safe to re-run without destroying existing structures or data.

CREATE SCHEMA IF NOT EXISTS auth;

-- 1. auth.resource_policy
-- Stores explicit permit/deny authorization policies for application and page resources.
-- Existing auth.access_policy (entity/field authorization) is left untouched.
CREATE TABLE IF NOT EXISTS auth.resource_policy (
    id               UUID PRIMARY KEY,
    application_id   UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    resource_type    VARCHAR(32) NOT NULL,
    resource_id      VARCHAR(150) NOT NULL,
    action           VARCHAR(50) NOT NULL,
    effect           VARCHAR(10) NOT NULL,
    subject_type     VARCHAR(32) NOT NULL,
    subject_id       VARCHAR(150) NOT NULL,
    department_scope VARCHAR(32) NOT NULL,
    department_id    UUID NULL REFERENCES auth.department(id) ON DELETE RESTRICT,
    status           VARCHAR(16) NOT NULL DEFAULT 'active',
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by       UUID NULL,
    updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by       UUID NULL,
    CONSTRAINT chk_resource_policy_effect CHECK (effect IN ('permit', 'deny')),
    CONSTRAINT chk_resource_policy_status CHECK (status IN ('active', 'revoked')),
    CONSTRAINT chk_resource_policy_subject_type CHECK (subject_type = 'role'),
    CONSTRAINT chk_resource_policy_resource_type CHECK (resource_type IN ('application', 'page')),
    CONSTRAINT chk_resource_policy_resource_action CHECK (
        (resource_type = 'application' AND action IN ('discover', 'access', 'admin'))
        OR (resource_type = 'page' AND action IN ('read', 'interact', 'design', 'publish'))
    ),
    CONSTRAINT chk_resource_policy_no_wildcard_or_blank CHECK (
        length(btrim(resource_id)) > 0
        AND resource_id = btrim(resource_id)
        AND position('*' IN resource_id) = 0
        AND length(btrim(action)) > 0
        AND action = btrim(action)
        AND position('*' IN action) = 0
        AND length(btrim(subject_id)) > 0
        AND subject_id = btrim(subject_id)
        AND position('*' IN subject_id) = 0
    ),
    CONSTRAINT chk_resource_policy_department_scope CHECK (
        (department_scope = 'global' AND department_id IS NULL)
        OR (department_scope = 'exact_department' AND department_id IS NOT NULL)
    )
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_auth_resource_policy_key
    ON auth.resource_policy (
        application_id,
        resource_type,
        resource_id,
        action,
        effect,
        subject_type,
        subject_id,
        department_scope,
        department_id
    ) NULLS NOT DISTINCT;

CREATE INDEX IF NOT EXISTS ix_auth_resource_policy_lookup
    ON auth.resource_policy (
        application_id,
        resource_type,
        resource_id,
        action,
        status,
        subject_type,
        subject_id,
        department_scope,
        department_id
    );

-- 2. auth.resource_policy_revision
-- Monotonic per-application policy revision counter for cache invalidation and concurrency control.
CREATE TABLE IF NOT EXISTS auth.resource_policy_revision (
    application_id UUID PRIMARY KEY REFERENCES definition.application(id) ON DELETE RESTRICT,
    revision       BIGINT NOT NULL DEFAULT 1,
    updated_at     TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT chk_resource_policy_revision_positive CHECK (revision >= 1)
);
