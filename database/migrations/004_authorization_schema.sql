-- A-3: Lightweight authorization schema (departments, principals, roles, entity/field access policies)
-- Target: PostgreSQL 16+ (tested on PostgreSQL 18)
-- Idempotent: safe to re-run without destroying existing structures or data.

CREATE SCHEMA IF NOT EXISTS auth;

CREATE TABLE IF NOT EXISTS auth.department (
    id                   UUID PRIMARY KEY,
    code                 VARCHAR(100) NOT NULL,
    name                 VARCHAR(200) NOT NULL,
    parent_department_id UUID NULL REFERENCES auth.department(id) ON DELETE RESTRICT,
    created_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_auth_department_code UNIQUE (code),
    CONSTRAINT chk_auth_department_code_format CHECK (code ~ '^[a-z][a-z0-9_]{0,99}$'),
    CONSTRAINT chk_auth_department_not_self_parent CHECK (parent_department_id IS NULL OR parent_department_id <> id)
);

CREATE TABLE IF NOT EXISTS auth.principal (
    id            UUID PRIMARY KEY,
    username      VARCHAR(100) NOT NULL,
    display_name  VARCHAR(200) NOT NULL,
    department_id UUID NULL REFERENCES auth.department(id) ON DELETE RESTRICT,
    api_key_hash  VARCHAR(64) NULL,
    is_active     BOOLEAN NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_auth_principal_username UNIQUE (username),
    CONSTRAINT uq_auth_principal_api_key_hash UNIQUE (api_key_hash),
    CONSTRAINT chk_auth_principal_username_format CHECK (username ~ '^[a-z][a-z0-9._-]{0,99}$'),
    CONSTRAINT chk_auth_principal_api_key_hash_hex CHECK (api_key_hash IS NULL OR api_key_hash ~ '^[0-9a-f]{64}$')
);

CREATE TABLE IF NOT EXISTS auth.role (
    id         UUID PRIMARY KEY,
    code       VARCHAR(100) NOT NULL,
    name       VARCHAR(200) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_auth_role_code UNIQUE (code),
    CONSTRAINT chk_auth_role_code_format CHECK (code ~ '^[a-z][a-z0-9_]{0,99}$')
);

CREATE TABLE IF NOT EXISTS auth.principal_role (
    principal_id        UUID NOT NULL REFERENCES auth.principal(id) ON DELETE CASCADE,
    role_id             UUID NOT NULL REFERENCES auth.role(id) ON DELETE CASCADE,
    scope_department_id UUID NULL REFERENCES auth.department(id) ON DELETE RESTRICT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT pk_auth_principal_role PRIMARY KEY (principal_id, role_id)
);

CREATE INDEX IF NOT EXISTS ix_auth_principal_role_dept
    ON auth.principal_role (scope_department_id)
    WHERE scope_department_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.access_policy (
    id                  UUID PRIMARY KEY,
    application_id      UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    entity_code         VARCHAR(150) NOT NULL,
    role_code           VARCHAR(100) NOT NULL,
    effect              VARCHAR(10) NOT NULL,
    record_scope_json   JSONB NOT NULL DEFAULT '{"kind":"none"}'::jsonb,
    field_policies_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    allow_aggregate     BOOLEAN NOT NULL DEFAULT FALSE,
    priority            INTEGER NOT NULL DEFAULT 100,
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_auth_access_policy_key UNIQUE (application_id, entity_code, role_code),
    CONSTRAINT chk_auth_access_policy_entity_code CHECK (entity_code ~ '^[a-z][a-z0-9_]{0,149}$'),
    CONSTRAINT chk_auth_access_policy_role_code CHECK (role_code ~ '^[a-z][a-z0-9_]{0,99}$'),
    CONSTRAINT chk_auth_access_policy_effect CHECK (effect IN ('permit', 'deny')),
    CONSTRAINT chk_auth_access_policy_scope_object CHECK (jsonb_typeof(record_scope_json) = 'object'),
    CONSTRAINT chk_auth_access_policy_fields_object CHECK (jsonb_typeof(field_policies_json) = 'object')
);

CREATE INDEX IF NOT EXISTS ix_auth_access_policy_lookup
    ON auth.access_policy (application_id, entity_code, is_active, priority);
