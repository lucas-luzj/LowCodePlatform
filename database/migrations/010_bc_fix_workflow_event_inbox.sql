-- Migration: 010_bc_fix_workflow_event_inbox.sql
-- Purpose: durable, recoverable workflow event inbox (BC-FIX-010).
-- Prerequisite: 009_bep_workflow_definition_immutability.sql
-- Idempotent: safe to re-run without duplicating or discarding events.

CREATE TABLE IF NOT EXISTS workflow.event_inbox (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    instance_id      UUID NOT NULL REFERENCES workflow.instance(id) ON DELETE CASCADE,
    wait_id          UUID NULL REFERENCES workflow.wait_state(id) ON DELETE CASCADE,
    step_id          VARCHAR(150) NOT NULL,
    source           VARCHAR(200) NOT NULL,
    event_id         VARCHAR(200) NOT NULL,
    payload          JSONB NULL,
    status           VARCHAR(30) NOT NULL DEFAULT 'Received',
    attempt_count    INTEGER NOT NULL DEFAULT 0,
    next_attempt_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    lease_owner      VARCHAR(200) NULL,
    lease_until      TIMESTAMPTZ NULL,
    last_error       TEXT NULL,
    received_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at     TIMESTAMPTZ NULL,
    CONSTRAINT uq_workflow_event_inbox UNIQUE (instance_id, step_id, source, event_id),
    CONSTRAINT chk_workflow_event_inbox_status CHECK (
        status IN ('Received', 'Processing', 'WaitUpdated', 'Advancing', 'Retry', 'Completed')
    ),
    CONSTRAINT chk_workflow_event_inbox_attempts CHECK (attempt_count >= 0)
);

CREATE INDEX IF NOT EXISTS ix_workflow_event_inbox_due
    ON workflow.event_inbox (status, next_attempt_at);

CREATE INDEX IF NOT EXISTS ix_workflow_event_inbox_instance
    ON workflow.event_inbox (instance_id, received_at, id);

ALTER TABLE workflow.wait_state
    ADD COLUMN IF NOT EXISTS completed_by_event_id UUID NULL;

DO $$
BEGIN
    IF to_regclass('workflow.processed_event') IS NOT NULL THEN
        INSERT INTO workflow.event_inbox (
            id, instance_id, wait_id, step_id, source, event_id, payload, status,
            attempt_count, next_attempt_at, received_at, updated_at, completed_at
        )
        SELECT
            p.id, p.instance_id, w.id, p.step_id, 'integration.endpoint',
            p.event_id, '{}'::jsonb, 'Completed',
            1, p.processed_at, p.processed_at, p.processed_at, p.processed_at
        FROM workflow.processed_event AS p
        LEFT JOIN workflow.wait_state AS w
          ON w.instance_id = p.instance_id AND w.step_id = p.step_id
        ON CONFLICT (id) DO NOTHING;

        UPDATE workflow.wait_state AS w
        SET completed_by_event_id = p.id
        FROM workflow.processed_event AS p
        WHERE w.instance_id = p.instance_id
          AND w.step_id = p.step_id
          AND w.status = 'Completed'
          AND w.completed_by_event_id IS NULL;
    END IF;
END
$$;

DROP TABLE IF EXISTS workflow.processed_event;
