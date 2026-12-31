-- Migration: 012_auth_principal_department_trigger_no_reactivate.sql
-- Purpose: Keep the deprecated principal.department_id compatibility trigger from
--          reactivating a membership that has explicitly been disabled.
-- Prerequisite: 005_principal_department.sql

CREATE OR REPLACE FUNCTION auth.sync_legacy_principal_department()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.department_id IS NOT NULL THEN
        UPDATE auth.principal_department
        SET is_primary = FALSE
        WHERE principal_id = NEW.id
          AND department_id <> NEW.department_id
          AND is_primary;

        INSERT INTO auth.principal_department (principal_id, department_id, is_primary, is_active)
        VALUES (NEW.id, NEW.department_id, TRUE, TRUE)
        ON CONFLICT (principal_id, department_id)
        DO UPDATE
        SET is_primary = auth.principal_department.is_active;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
