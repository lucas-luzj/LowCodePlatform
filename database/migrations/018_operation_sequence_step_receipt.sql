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
    CONSTRAINT ck_operation_sequence_failed_has_error CHECK (
        status <> 'Failed' OR error_code IS NOT NULL
    ),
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
    ),
    CONSTRAINT ck_operation_sequence_compensation_requires_binding CHECK (
        compensation_status IS NULL OR compensation_operation_id IS NOT NULL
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


CREATE OR REPLACE FUNCTION operation.validate_sequence_step_receipt()
RETURNS TRIGGER AS $$
DECLARE
    parent_application_id UUID;
    child_application_id UUID;
    child_operation_id VARCHAR(150);
    child_operation_version INTEGER;
    compensation_application_id UUID;
    compensation_operation_id VARCHAR(150);
    compensation_operation_version INTEGER;
BEGIN
    SELECT application_id INTO parent_application_id
    FROM operation.execution
    WHERE id = NEW.parent_execution_id;

    IF parent_application_id IS DISTINCT FROM NEW.application_id THEN
        RAISE EXCEPTION 'Sequence receipt application must match parent execution application'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF NEW.child_execution_id IS NOT NULL THEN
        SELECT application_id, operation_id, operation_version
        INTO child_application_id, child_operation_id, child_operation_version
        FROM operation.execution
        WHERE id = NEW.child_execution_id;
        IF child_application_id IS DISTINCT FROM NEW.application_id
            OR child_operation_id IS DISTINCT FROM NEW.operation_id
            OR child_operation_version IS DISTINCT FROM NEW.operation_version THEN
            RAISE EXCEPTION 'Sequence child execution does not match the pinned step Operation'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
    END IF;

    IF NEW.compensation_execution_id IS NOT NULL THEN
        SELECT application_id, operation_id, operation_version
        INTO compensation_application_id, compensation_operation_id, compensation_operation_version
        FROM operation.execution
        WHERE id = NEW.compensation_execution_id;
        IF compensation_application_id IS DISTINCT FROM NEW.application_id
            OR compensation_operation_id IS DISTINCT FROM NEW.compensation_operation_id
            OR compensation_operation_version IS DISTINCT FROM NEW.compensation_operation_version THEN
            RAISE EXCEPTION 'Sequence compensation execution does not match the pinned compensation Operation'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
    END IF;

    IF NEW.status = 'Succeeded'
        AND (NEW.child_execution_id IS NULL OR NEW.projected_output IS NULL) THEN
        RAISE EXCEPTION 'Succeeded sequence step requires child execution and projected output'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF NEW.compensation_status = 'Compensated' AND NEW.compensation_execution_id IS NULL THEN
        RAISE EXCEPTION 'Compensated sequence step requires compensation execution'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF NEW.compensation_status = 'CompensationFailed' AND NEW.compensation_error_code IS NULL THEN
        RAISE EXCEPTION 'CompensationFailed sequence step requires compensation error code'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF ROW(
            NEW.id, NEW.application_id, NEW.parent_execution_id, NEW.step_id, NEW.step_order,
            NEW.operation_id, NEW.operation_version, NEW.child_idempotency_key, NEW.input_hash,
            NEW.compensation_operation_id, NEW.compensation_operation_version,
            NEW.compensation_idempotency_key, NEW.created_at
        ) IS DISTINCT FROM ROW(
            OLD.id, OLD.application_id, OLD.parent_execution_id, OLD.step_id, OLD.step_order,
            OLD.operation_id, OLD.operation_version, OLD.child_idempotency_key, OLD.input_hash,
            OLD.compensation_operation_id, OLD.compensation_operation_version,
            OLD.compensation_idempotency_key, OLD.created_at
        ) THEN
            RAISE EXCEPTION 'Sequence receipt identity and pinned bindings are immutable'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF NOT (
            OLD.status = NEW.status
            OR (OLD.status = 'Pending' AND NEW.status = 'Running')
            OR (OLD.status = 'Running' AND NEW.status IN ('Succeeded', 'Failed'))
        ) THEN
            RAISE EXCEPTION 'Invalid Operation sequence step status transition: % -> %', OLD.status, NEW.status
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF NOT (
            OLD.compensation_status IS NOT DISTINCT FROM NEW.compensation_status
            OR (OLD.compensation_status IS NULL AND NEW.compensation_status IN ('Pending', 'Running'))
            OR (OLD.compensation_status = 'Pending' AND NEW.compensation_status = 'Running')
            OR (OLD.compensation_status = 'Running' AND NEW.compensation_status IN ('Compensated', 'CompensationFailed'))
        ) THEN
            RAISE EXCEPTION 'Invalid Operation sequence compensation status transition: % -> %', OLD.compensation_status, NEW.compensation_status
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF OLD.status = 'Succeeded'
            AND (NEW.child_execution_id IS DISTINCT FROM OLD.child_execution_id
                OR NEW.projected_output IS DISTINCT FROM OLD.projected_output) THEN
            RAISE EXCEPTION 'Successful sequence step execution result is immutable'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF OLD.compensation_execution_id IS NOT NULL
            AND NEW.compensation_execution_id IS DISTINCT FROM OLD.compensation_execution_id THEN
            RAISE EXCEPTION 'Sequence compensation execution identity is immutable'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        IF NEW.revision <> OLD.revision + 1 THEN
            RAISE EXCEPTION 'Sequence receipt revision must advance exactly once'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_operation_sequence_receipt_validate ON operation.sequence_step_receipt;
CREATE TRIGGER trg_operation_sequence_receipt_validate
    BEFORE INSERT OR UPDATE ON operation.sequence_step_receipt
    FOR EACH ROW
    EXECUTE FUNCTION operation.validate_sequence_step_receipt();

CREATE OR REPLACE FUNCTION operation.prevent_sequence_step_receipt_delete()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'Operation sequence step receipts cannot be deleted'
        USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_operation_sequence_receipt_no_delete ON operation.sequence_step_receipt;
CREATE TRIGGER trg_operation_sequence_receipt_no_delete
    BEFORE DELETE ON operation.sequence_step_receipt
    FOR EACH ROW
    EXECUTE FUNCTION operation.prevent_sequence_step_receipt_delete();
