-- Migration: 013_auth_access_policy_revision_trigger.sql
-- Purpose: include entity/field access-policy changes in the shared per-application A3 revision.
-- Target: PostgreSQL 16+.
-- Idempotent: replaces the trigger function and trigger without changing policy rows.

CREATE SCHEMA IF NOT EXISTS auth;

CREATE OR REPLACE FUNCTION auth.bump_resource_policy_revision_from_access_policy()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
        VALUES (NEW.application_id, 1, now())
        ON CONFLICT (application_id) DO UPDATE
        SET revision = auth.resource_policy_revision.revision + 1,
            updated_at = now();
        RETURN NEW;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
        VALUES (NEW.application_id, 1, now())
        ON CONFLICT (application_id) DO UPDATE
        SET revision = auth.resource_policy_revision.revision + 1,
            updated_at = now();

        IF OLD.application_id IS DISTINCT FROM NEW.application_id THEN
            INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
            VALUES (OLD.application_id, 1, now())
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
        END IF;
        RETURN NEW;
    ELSIF TG_OP = 'DELETE' THEN
        INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
        VALUES (OLD.application_id, 1, now())
        ON CONFLICT (application_id) DO UPDATE
        SET revision = auth.resource_policy_revision.revision + 1,
            updated_at = now();
        RETURN OLD;
    END IF;

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_access_policy_revision ON auth.access_policy;

CREATE TRIGGER trg_access_policy_revision
AFTER INSERT OR UPDATE OR DELETE ON auth.access_policy
FOR EACH ROW
EXECUTE FUNCTION auth.bump_resource_policy_revision_from_access_policy();
