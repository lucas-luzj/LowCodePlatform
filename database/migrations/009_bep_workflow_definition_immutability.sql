-- Migration: 009_bep_workflow_definition_immutability.sql
-- Purpose: BC-FIX-005 database-level immutability for published/deprecated BEP and Workflow
--          definitions (operation.bep_definition and workflow.definition). Mirrors the
--          operation.definition_version protection introduced in 006.
-- Target: PostgreSQL 16+ (verified on local PostgreSQL 18)
-- Prerequisite: 006_operation_workflow_runtime.sql
-- Idempotent: CREATE OR REPLACE FUNCTION + DROP TRIGGER IF EXISTS + CREATE TRIGGER.

CREATE OR REPLACE FUNCTION operation.prevent_published_bep_definition_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status = 'published' OR OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Cannot delete published or deprecated BEP definition (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF OLD.status = 'published' THEN
            IF NEW.status IS DISTINCT FROM 'deprecated' THEN
                RAISE EXCEPTION 'Published BEP definition can only transition to deprecated (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;

            IF NEW.id IS DISTINCT FROM OLD.id
               OR NEW.application_id IS DISTINCT FROM OLD.application_id
               OR NEW.bep_id IS DISTINCT FROM OLD.bep_id
               OR NEW.version IS DISTINCT FROM OLD.version
               OR NEW.schema_version IS DISTINCT FROM OLD.schema_version
               OR NEW.content IS DISTINCT FROM OLD.content
               OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
               OR NEW.created_at IS DISTINCT FROM OLD.created_at
               OR NEW.created_by IS DISTINCT FROM OLD.created_by
               OR NEW.published_at IS DISTINCT FROM OLD.published_at THEN
                RAISE EXCEPTION 'Published BEP definition is immutable (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
        END IF;

        IF OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Deprecated BEP definition is immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_bep_definition_immutable ON operation.bep_definition;
CREATE TRIGGER trg_bep_definition_immutable
    BEFORE UPDATE OR DELETE ON operation.bep_definition
    FOR EACH ROW
    EXECUTE FUNCTION operation.prevent_published_bep_definition_mutation();

CREATE OR REPLACE FUNCTION workflow.prevent_published_workflow_definition_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status = 'published' OR OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Cannot delete published or deprecated workflow definition (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF OLD.status = 'published' THEN
            IF NEW.status IS DISTINCT FROM 'deprecated' THEN
                RAISE EXCEPTION 'Published workflow definition can only transition to deprecated (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;

            IF NEW.id IS DISTINCT FROM OLD.id
               OR NEW.application_id IS DISTINCT FROM OLD.application_id
               OR NEW.workflow_id IS DISTINCT FROM OLD.workflow_id
               OR NEW.version IS DISTINCT FROM OLD.version
               OR NEW.schema_version IS DISTINCT FROM OLD.schema_version
               OR NEW.content IS DISTINCT FROM OLD.content
               OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
               OR NEW.created_at IS DISTINCT FROM OLD.created_at
               OR NEW.created_by IS DISTINCT FROM OLD.created_by
               OR NEW.published_at IS DISTINCT FROM OLD.published_at THEN
                RAISE EXCEPTION 'Published workflow definition is immutable (id=%)', OLD.id
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
        END IF;

        IF OLD.status = 'deprecated' THEN
            RAISE EXCEPTION 'Deprecated workflow definition is immutable (id=%)', OLD.id
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;

        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_workflow_definition_immutable ON workflow.definition;
CREATE TRIGGER trg_workflow_definition_immutable
    BEFORE UPDATE OR DELETE ON workflow.definition
    FOR EACH ROW
    EXECUTE FUNCTION workflow.prevent_published_workflow_definition_mutation();
