-- REM-OP-004: Workflow action acceptance records an Operation execution with status
-- 'Accepted' until the asynchronous Workflow consumer finalizes it as Succeeded/Failed.
-- Extend the execution status CHECK constraint accordingly (idempotent).

ALTER TABLE operation.execution
    DROP CONSTRAINT IF EXISTS chk_operation_exec_status;

ALTER TABLE operation.execution
    ADD CONSTRAINT chk_operation_exec_status
    CHECK (status IN ('Succeeded', 'Rejected', 'Failed', 'OutcomeUnknown', 'InProgress', 'Accepted'));
