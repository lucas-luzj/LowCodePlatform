-- Migration: 006_operation_workflow_runtime.sql
-- Purpose: Phase B runtime schema: Operation definitions/executions/idempotency/audit/outbox,
--          BEP instances/node executions, Workflow definitions/instances/HumanTask/Wait/Event.
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 001_definition_schema.sql, 004_authorization_schema.sql, 005_principal_department.sql
-- Idempotent: safe to re-run without destroying existing structures or data.

CREATE SCHEMA IF NOT EXISTS operation;

-- 1. Operation definition master + immutable published versions
CREATE TABLE IF NOT EXISTS operation.definition (
    id                UUID PRIMARY KEY,
    application_id    UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    operation_id      VARCHAR(150) NOT NULL,
    current_version   INTEGER NOT NULL DEFAULT 1,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by        UUID NULL,
    modified_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by       UUID NULL,
    CONSTRAINT uq_operation_definition_app_op UNIQUE (application_id, operation_id),
    CONSTRAINT chk_operation_definition_id_format CHECK (operation_id ~ '^[a-z][a-z0-9_]{0,149}$'),
    CONSTRAINT ck_operation_current_version CHECK (current_version >= 1)
);

CREATE TABLE IF NOT EXISTS operation.definition_version (
    id               UUID PRIMARY KEY,
    definition_id    UUID NOT NULL REFERENCES operation.definition(id) ON DELETE RESTRICT,
    version          INTEGER NOT NULL,
    schema_version   VARCHAR(30) NOT NULL,
    status           VARCHAR(30) NOT NULL,
    content          JSONB NOT NULL,
    content_hash     VARCHAR(128) NOT NULL,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by       UUID NULL,
    validated_at     TIMESTAMPTZ NULL,
    published_at     TIMESTAMPTZ NULL,
    CONSTRAINT uq_operation_definition_version UNIQUE (definition_id, version),
    CONSTRAINT ck_operation_version_positive CHECK (version >= 1),
    CONSTRAINT ck_operation_status CHECK (status IN ('draft', 'validated', 'published', 'deprecated')),
    CONSTRAINT ck_operation_content_object CHECK (jsonb_typeof(content) = 'object'),
    CONSTRAINT ck_operation_hash_format CHECK (content_hash LIKE 'sha256:%')
);

CREATE INDEX IF NOT EXISTS ix_operation_definition_app
    ON operation.definition (application_id, operation_id);

CREATE OR REPLACE FUNCTION operation.prevent_published_version_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status = 'published' OR OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Cannot delete published or deprecated operation definition version (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF OLD.status = 'published' THEN
            IF NEW.status IS DISTINCT FROM 'deprecated' THEN
                RAISE EXCEPTION 'Published operation definition version can only transition to deprecated (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;

            IF NEW.id IS DISTINCT FROM OLD.id
               OR NEW.definition_id IS DISTINCT FROM OLD.definition_id
               OR NEW.version IS DISTINCT FROM OLD.version
               OR NEW.schema_version IS DISTINCT FROM OLD.schema_version
               OR NEW.content IS DISTINCT FROM OLD.content
               OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
               OR NEW.created_at IS DISTINCT FROM OLD.created_at
               OR NEW.created_by IS DISTINCT FROM OLD.created_by
               OR NEW.validated_at IS DISTINCT FROM OLD.validated_at
               OR NEW.published_at IS DISTINCT FROM OLD.published_at THEN
                RAISE EXCEPTION 'Published operation definition version is immutable (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
        END IF;

        IF OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Deprecated operation definition version is immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_operation_definition_version_immutable ON operation.definition_version;
CREATE TRIGGER trg_operation_definition_version_immutable
    BEFORE UPDATE OR DELETE ON operation.definition_version
    FOR EACH ROW
    EXECUTE FUNCTION operation.prevent_published_version_mutation();

-- 2. Operation executions
CREATE TABLE IF NOT EXISTS operation.execution (
    id                    UUID PRIMARY KEY,
    application_id        UUID NOT NULL,
    operation_id          VARCHAR(150) NOT NULL,
    operation_version     INTEGER NOT NULL,
    principal_id          UUID NOT NULL,
    active_department_id  UUID NULL,
    target_entity_id      VARCHAR(150) NULL,
    target_record_id      UUID NULL,
    idempotency_key       VARCHAR(200) NULL,
    input_hash            VARCHAR(64) NOT NULL,
    status                VARCHAR(30) NOT NULL,
    result_code           VARCHAR(100) NULL,
    result_message        TEXT NULL,
    output                JSONB NULL,
    correlation_id        VARCHAR(100) NOT NULL,
    started_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at          TIMESTAMPTZ NULL,
    rule_versions         JSONB NOT NULL DEFAULT '[]'::jsonb,
    CONSTRAINT chk_operation_exec_status CHECK (status IN ('Succeeded', 'Rejected', 'Failed', 'OutcomeUnknown', 'InProgress')),
    CONSTRAINT chk_operation_exec_output CHECK (output IS NULL OR jsonb_typeof(output) = 'object'),
    CONSTRAINT chk_operation_exec_rules CHECK (jsonb_typeof(rule_versions) = 'array')
);

CREATE INDEX IF NOT EXISTS ix_operation_execution_target
    ON operation.execution (application_id, target_entity_id, target_record_id, started_at DESC);

CREATE INDEX IF NOT EXISTS ix_operation_execution_principal
    ON operation.execution (principal_id, started_at DESC);

-- 3. Idempotency records (unique constraint is the single source of truth)
CREATE TABLE IF NOT EXISTS operation.idempotency_record (
    id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    application_id     UUID NOT NULL,
    operation_id       VARCHAR(150) NOT NULL,
    operation_version  INTEGER NOT NULL,
    idempotency_key    VARCHAR(200) NOT NULL,
    input_hash         VARCHAR(64) NOT NULL,
    status             VARCHAR(30) NOT NULL,
    execution_id       UUID NOT NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    created_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    expires_at         TIMESTAMPTZ NULL,
    CONSTRAINT uq_operation_idempotency UNIQUE (application_id, operation_id, operation_version, idempotency_key),
    CONSTRAINT chk_operation_idempotency_status CHECK (status IN ('InProgress', 'Completed', 'Failed'))
);

-- 4. Append-only operation audit trail
CREATE TABLE IF NOT EXISTS operation.audit_event (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    occurred_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
    execution_id          UUID NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    application_id        UUID NOT NULL,
    operation_id          VARCHAR(150) NOT NULL,
    operation_version     INTEGER NOT NULL,
    principal_id          UUID NOT NULL,
    active_department_id  UUID NULL,
    target_entity_id      VARCHAR(150) NULL,
    target_record_id      UUID NULL,
    action                VARCHAR(100) NOT NULL,
    result                VARCHAR(30) NOT NULL,
    correlation_id        VARCHAR(100) NOT NULL,
    input_hash            VARCHAR(64) NULL,
    rule_versions         JSONB NOT NULL DEFAULT '[]'::jsonb,
    payload               JSONB NOT NULL DEFAULT '{}'::jsonb,
    CONSTRAINT chk_operation_audit_payload CHECK (jsonb_typeof(payload) = 'object'),
    CONSTRAINT chk_operation_audit_rules CHECK (jsonb_typeof(rule_versions) = 'array')
);

CREATE INDEX IF NOT EXISTS ix_operation_audit_execution
    ON operation.audit_event (execution_id);

CREATE INDEX IF NOT EXISTS ix_operation_audit_target
    ON operation.audit_event (application_id, target_entity_id, target_record_id, occurred_at DESC);

CREATE OR REPLACE FUNCTION operation.prevent_audit_mutation()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'operation.audit_event is append-only and cannot be modified or deleted'
        USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_operation_audit_append_only ON operation.audit_event;
CREATE TRIGGER trg_operation_audit_append_only
    BEFORE UPDATE OR DELETE ON operation.audit_event
    FOR EACH ROW
    EXECUTE FUNCTION operation.prevent_audit_mutation();

-- 5. Transactional outbox
CREATE TABLE IF NOT EXISTS operation.outbox_event (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    execution_id     UUID NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    application_id   UUID NOT NULL,
    event_type       VARCHAR(200) NOT NULL,
    aggregate_type   VARCHAR(150) NULL,
    aggregate_id     UUID NULL,
    payload          JSONB NOT NULL DEFAULT '{}'::jsonb,
    status           VARCHAR(30) NOT NULL DEFAULT 'pending',
    attempt_count    INTEGER NOT NULL DEFAULT 0,
    max_attempts     INTEGER NOT NULL DEFAULT 5,
    next_attempt_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    lease_owner      VARCHAR(100) NULL,
    lease_until      TIMESTAMPTZ NULL,
    last_error       TEXT NULL,
    correlation_id   VARCHAR(100) NULL,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    published_at     TIMESTAMPTZ NULL,
    CONSTRAINT chk_operation_outbox_status CHECK (status IN ('pending', 'published', 'failed', 'dead_letter')),
    CONSTRAINT chk_operation_outbox_attempts CHECK (attempt_count >= 0),
    CONSTRAINT chk_operation_outbox_payload CHECK (jsonb_typeof(payload) = 'object')
);

CREATE INDEX IF NOT EXISTS ix_operation_outbox_due
    ON operation.outbox_event (status, next_attempt_at);

CREATE INDEX IF NOT EXISTS ix_operation_outbox_execution
    ON operation.outbox_event (execution_id);

-- 6. BEP definitions / instances / node executions
CREATE TABLE IF NOT EXISTS operation.bep_definition (
    id              UUID PRIMARY KEY,
    application_id  UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    bep_id          VARCHAR(150) NOT NULL,
    version         INTEGER NOT NULL DEFAULT 1,
    status          VARCHAR(30) NOT NULL DEFAULT 'draft',
    schema_version  VARCHAR(30) NOT NULL DEFAULT '1.0.0',
    content         JSONB NOT NULL,
    content_hash    VARCHAR(128) NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by      UUID NULL,
    published_at    TIMESTAMPTZ NULL,
    CONSTRAINT uq_bep_definition_version UNIQUE (application_id, bep_id, version),
    CONSTRAINT ck_bep_status CHECK (status IN ('draft', 'published', 'deprecated')),
    CONSTRAINT ck_bep_content_object CHECK (jsonb_typeof(content) = 'object')
);

CREATE TABLE IF NOT EXISTS operation.bep_instance (
    id                    UUID PRIMARY KEY,
    application_id        UUID NOT NULL,
    bep_id                VARCHAR(150) NOT NULL,
    bep_version           INTEGER NOT NULL,
    principal_id          UUID NOT NULL,
    active_department_id  UUID NULL,
    status                VARCHAR(30) NOT NULL,
    context               JSONB NOT NULL DEFAULT '{}'::jsonb,
    output                JSONB NULL,
    error_code            VARCHAR(100) NULL,
    error_message         TEXT NULL,
    correlation_id        VARCHAR(100) NOT NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at          TIMESTAMPTZ NULL,
    CONSTRAINT chk_bep_instance_status CHECK (status IN ('Running', 'Succeeded', 'Failed', 'Rejected', 'Cancelled', 'OutcomeUnknown')),
    CONSTRAINT chk_bep_instance_context CHECK (jsonb_typeof(context) = 'object')
);

CREATE TABLE IF NOT EXISTS operation.bep_node_execution (
    id             UUID PRIMARY KEY,
    instance_id    UUID NOT NULL REFERENCES operation.bep_instance(id) ON DELETE CASCADE,
    node_id        VARCHAR(150) NOT NULL,
    node_type      VARCHAR(50) NOT NULL,
    status         VARCHAR(30) NOT NULL,
    attempt        INTEGER NOT NULL DEFAULT 0,
    input          JSONB NULL,
    output         JSONB NULL,
    error_code     VARCHAR(100) NULL,
    error_message  TEXT NULL,
    started_at     TIMESTAMPTZ NULL,
    completed_at   TIMESTAMPTZ NULL,
    CONSTRAINT uq_bep_node_execution UNIQUE (instance_id, node_id),
    CONSTRAINT chk_bep_node_status CHECK (status IN ('Pending', 'Running', 'Succeeded', 'Failed', 'Skipped', 'Waiting')),
    CONSTRAINT chk_bep_node_attempt CHECK (attempt >= 0)
);

-- 7. Workflow definitions / instances / HumanTask / waits / processed events
CREATE SCHEMA IF NOT EXISTS workflow;

CREATE TABLE IF NOT EXISTS workflow.definition (
    id              UUID PRIMARY KEY,
    application_id  UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    workflow_id     VARCHAR(150) NOT NULL,
    version         INTEGER NOT NULL DEFAULT 1,
    status          VARCHAR(30) NOT NULL DEFAULT 'draft',
    schema_version  VARCHAR(30) NOT NULL DEFAULT '1.0.0',
    content         JSONB NOT NULL,
    content_hash    VARCHAR(128) NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by      UUID NULL,
    published_at    TIMESTAMPTZ NULL,
    CONSTRAINT uq_workflow_definition_version UNIQUE (application_id, workflow_id, version),
    CONSTRAINT ck_workflow_status CHECK (status IN ('draft', 'published', 'deprecated')),
    CONSTRAINT ck_workflow_content_object CHECK (jsonb_typeof(content) = 'object')
);

CREATE TABLE IF NOT EXISTS workflow.instance (
    id                    UUID PRIMARY KEY,
    application_id        UUID NOT NULL,
    workflow_id           VARCHAR(150) NOT NULL,
    workflow_version      INTEGER NOT NULL,
    business_key          VARCHAR(200) NULL,
    target_entity_id      VARCHAR(150) NULL,
    target_record_id      UUID NULL,
    status                VARCHAR(30) NOT NULL,
    current_step_id       VARCHAR(150) NULL,
    context               JSONB NOT NULL DEFAULT '{}'::jsonb,
    principal_id          UUID NOT NULL,
    active_department_id  UUID NULL,
    correlation_id        VARCHAR(100) NOT NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at          TIMESTAMPTZ NULL,
    CONSTRAINT chk_workflow_instance_status CHECK (
        status IN ('Running', 'Waiting', 'Completed', 'Rejected', 'Cancelled', 'Failed', 'ManualRecovery')
    ),
    CONSTRAINT chk_workflow_instance_context CHECK (jsonb_typeof(context) = 'object')
);

CREATE INDEX IF NOT EXISTS ix_workflow_instance_business_key
    ON workflow.instance (application_id, workflow_id, business_key);

CREATE TABLE IF NOT EXISTS workflow.human_task (
    id                       UUID PRIMARY KEY,
    instance_id              UUID NOT NULL REFERENCES workflow.instance(id) ON DELETE CASCADE,
    step_id                  VARCHAR(150) NOT NULL,
    title                    VARCHAR(300) NOT NULL,
    description              TEXT NULL,
    assignee_principal_id    UUID NULL,
    candidate_roles          JSONB NOT NULL DEFAULT '[]'::jsonb,
    candidate_departments    JSONB NOT NULL DEFAULT '[]'::jsonb,
    status                   VARCHAR(30) NOT NULL DEFAULT 'Pending',
    input_schema             JSONB NULL,
    input                    JSONB NULL,
    result                   JSONB NULL,
    due_at                   TIMESTAMPTZ NULL,
    priority                 INTEGER NOT NULL DEFAULT 100,
    created_at               TIMESTAMPTZ NOT NULL DEFAULT now(),
    claimed_at               TIMESTAMPTZ NULL,
    claimed_by               UUID NULL,
    completed_at             TIMESTAMPTZ NULL,
    completed_by             UUID NULL,
    CONSTRAINT uq_workflow_human_task_step UNIQUE (instance_id, step_id),
    CONSTRAINT chk_workflow_human_task_status CHECK (
        status IN ('Pending', 'Claimed', 'Completed', 'Rejected', 'Cancelled', 'Expired')
    ),
    CONSTRAINT chk_workflow_human_task_roles CHECK (jsonb_typeof(candidate_roles) = 'array'),
    CONSTRAINT chk_workflow_human_task_depts CHECK (jsonb_typeof(candidate_departments) = 'array')
);

CREATE INDEX IF NOT EXISTS ix_workflow_human_task_status
    ON workflow.human_task (status, due_at);

CREATE TABLE IF NOT EXISTS workflow.wait_state (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    instance_id   UUID NOT NULL REFERENCES workflow.instance(id) ON DELETE CASCADE,
    step_id       VARCHAR(150) NOT NULL,
    wait_type     VARCHAR(30) NOT NULL,
    event_name    VARCHAR(200) NULL,
    due_at        TIMESTAMPTZ NULL,
    status        VARCHAR(30) NOT NULL DEFAULT 'Waiting',
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at  TIMESTAMPTZ NULL,
    CONSTRAINT uq_workflow_wait_step UNIQUE (instance_id, step_id),
    CONSTRAINT chk_workflow_wait_type CHECK (wait_type IN ('timer', 'event')),
    CONSTRAINT chk_workflow_wait_status CHECK (status IN ('Waiting', 'Completed', 'Expired', 'Cancelled'))
);

CREATE INDEX IF NOT EXISTS ix_workflow_wait_due
    ON workflow.wait_state (status, due_at);

CREATE TABLE IF NOT EXISTS workflow.processed_event (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    instance_id   UUID NOT NULL,
    step_id       VARCHAR(150) NOT NULL,
    event_id      VARCHAR(200) NOT NULL,
    processed_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_workflow_processed_event UNIQUE (instance_id, step_id, event_id)
);
