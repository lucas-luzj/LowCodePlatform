-- REM-OP-004: make Operation execution acceptance idempotent on the Workflow side.
-- REM-OP-007: add an explicit optimistic version to HumanTask state transitions.

ALTER TABLE workflow.instance
    ADD COLUMN IF NOT EXISTS operation_execution_id UUID NULL;

CREATE UNIQUE INDEX IF NOT EXISTS uq_workflow_instance_operation_execution_id
    ON workflow.instance (operation_execution_id)
    WHERE operation_execution_id IS NOT NULL;

ALTER TABLE workflow.human_task
    ADD COLUMN IF NOT EXISTS version INTEGER NOT NULL DEFAULT 1;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'chk_workflow_human_task_version'
          AND conrelid = 'workflow.human_task'::regclass
    ) THEN
        ALTER TABLE workflow.human_task
            ADD CONSTRAINT chk_workflow_human_task_version CHECK (version >= 1);
    END IF;
END
$$;

CREATE TABLE IF NOT EXISTS workflow.operation_action_receipt (
    operation_execution_id UUID PRIMARY KEY,
    application_id UUID NOT NULL,
    task_id UUID NOT NULL REFERENCES workflow.human_task(id),
    action VARCHAR(30) NOT NULL,
    request_fingerprint CHAR(64) NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'Pending',
    result JSONB NULL,
    error_code VARCHAR(100) NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at TIMESTAMPTZ NULL,
    CONSTRAINT chk_workflow_operation_action_receipt_action
        CHECK (action IN ('claim', 'complete', 'reject', 'transfer')),
    CONSTRAINT chk_workflow_operation_action_receipt_status
        CHECK (status IN ('Pending', 'Completed', 'Failed'))
);

CREATE INDEX IF NOT EXISTS ix_workflow_operation_action_receipt_task
    ON workflow.operation_action_receipt (task_id, created_at DESC);
