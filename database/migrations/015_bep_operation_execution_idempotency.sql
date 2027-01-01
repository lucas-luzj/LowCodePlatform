-- Make Operation-triggered BEP starts idempotent across at-least-once outbox delivery.
-- API/manual BEP starts keep NULL and are not deduplicated by this key.
ALTER TABLE operation.bep_instance
    ADD COLUMN IF NOT EXISTS operation_execution_id uuid NULL;

CREATE UNIQUE INDEX IF NOT EXISTS ux_bep_instance_operation_execution_id
    ON operation.bep_instance (operation_execution_id)
    WHERE operation_execution_id IS NOT NULL;

COMMENT ON COLUMN operation.bep_instance.operation_execution_id IS
    'Operation execution that accepted this BEP start; unique non-null identity for at-least-once Business Action delivery.';
