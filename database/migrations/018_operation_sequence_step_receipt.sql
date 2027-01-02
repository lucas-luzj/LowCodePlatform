-- R2 DEC-04: durable per-step receipt for non-atomic Operation sequences.
-- Child Operations retain their own transactions and idempotency records. This table is the
-- resumable orchestration checkpoint; it must never imply cross-Operation atomic rollback.

CREATE TABLE IF NOT EXISTS operation.sequence_step_receipt (
    id                          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    application_id              UUID NOT NULL REFERENCES definition.application(id) ON DELETE RESTRICT,
    parent_execution_id         UUID NOT NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    step_id                     VARCHAR(64) NOT NULL,
    step_order                  SMALLINT NOT NULL,
    operation_id                VARCHAR(150) NOT NULL,
    operation_version           INTEGER NOT NULL,
    status                      VARCHAR(30) NOT NULL DEFAULT 'Pending',
    child_idempotency_key       VARCHAR(200) NOT NULL,
    child_execution_id          UUID NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    input_hash                  VARCHAR(64) NOT NULL,
    projected_output            JSONB NULL,
    error_code                  VARCHAR(100) NULL,
    error_message               VARCHAR(500) NULL,
    compensation_operation_id   VARCHAR(150) NULL,
    compensation_operation_version INTEGER NULL,
    compensation_idempotency_key VARCHAR(200) NULL,
    compensation_status         VARCHAR(30) NULL,
    compensation_execution_id   UUID NULL REFERENCES operation.execution(id) ON DELETE RESTRICT,
    compensation_error_code     VARCHAR(100) NULL,
    compensation_error_message  VARCHAR(500) NULL,
    started_at                  TIMESTAMPTZ NULL,
    completed_at                TIMESTAMPTZ NULL,
    compensation_started_at     TIMESTAMPTZ NULL,
    compensation_completed_at   TIMESTAMPTZ NULL,
    revision                    BIGINT NOT NULL DEFAULT 0,
    created_at                  TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at                  TIMESTAMPTZ NOT NULL DEFAULT now(),

    CONSTRAINT uq_operation_sequence_step UNIQUE (parent_execution_id, step_id),
    CONSTRAINT uq_operation_sequence_order UNIQUE (parent_execution_id, step_order),
    CONSTRAINT uq_operation_sequence_child_key UNIQUE (application_id, child_idempotency_key),
    CONSTRAINT uq_operation_sequence_compensation_key UNIQUE (application_id, compensation_idempotency_key),
    CONSTRAINT ck_operation_sequence_step_order CHECK (step_order BETWEEN 0 AND 15),
    CONSTRAINT ck_operation_sequence_version CHECK (operation_version >= 1),
    CONSTRAINT ck_operation_sequence_input_hash CHECK (input_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_operation_sequence_step_status CHECK (status IN ('Pending', 'Running', 'Succeeded', 'Failed')),
    CONSTRAINT ck_operation_sequence_compensation_version CHECK (
        compensation_operation_version IS NULL OR compensation_operation_version >= 1
    ),
    CONSTRAINT ck_operation_sequence_compensation_status CHECK (
        compensation_status IS NULL OR compensation_status IN ('Pending', 'Running', 'Compensated', 'CompensationFailed')
    ),
    CONSTRAINT ck_operation_sequence_projection CHECK (
        projected_output IS NULL OR jsonb_typeof(projected_output) = 'object'
    ),
    CONSTRAINT ck_operation_sequence_compensation_binding CHECK (
        (compensation_operation_id IS NULL AND compensation_operation_version IS NULL
            AND compensation_idempotency_key IS NULL)
        OR
        (compensation_operation_id IS NOT NULL AND compensation_operation_version IS NOT NULL
            AND compensation_idempotency_key IS NOT NULL)
    )
);

CREATE INDEX IF NOT EXISTS ix_operation_sequence_receipt_parent
    ON operation.sequence_step_receipt (parent_execution_id, step_order);

CREATE INDEX IF NOT EXISTS ix_operation_sequence_receipt_recovery
    ON operation.sequence_step_receipt (status, compensation_status, updated_at)
    WHERE status IN ('Pending', 'Running', 'Succeeded')
       OR compensation_status IN ('Pending', 'Running');

COMMENT ON TABLE operation.sequence_step_receipt IS
    'R2 DEC-04 durable step checkpoints. Each child Operation commits independently; this receipt enables deterministic retry and reverse-order compensation without claiming a shared transaction.';
