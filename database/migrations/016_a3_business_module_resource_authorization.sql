-- Migration: 016_a3_business_module_resource_authorization.sql
-- Purpose: Enable the approved A3 business_module resource/action vocabulary.
-- Idempotent: safe to re-run.

BEGIN;

ALTER TABLE auth.resource_policy
    DROP CONSTRAINT IF EXISTS chk_resource_policy_resource_type;

ALTER TABLE auth.resource_policy
    DROP CONSTRAINT IF EXISTS chk_resource_policy_resource_action;

ALTER TABLE auth.resource_policy
    ADD CONSTRAINT chk_resource_policy_resource_type
    CHECK (resource_type IN ('application', 'page', 'business_module'));

ALTER TABLE auth.resource_policy
    ADD CONSTRAINT chk_resource_policy_resource_action
    CHECK (
        (resource_type = 'application' AND action IN ('discover', 'access', 'admin'))
        OR (resource_type = 'page' AND action IN ('read', 'interact', 'design', 'publish'))
        OR (resource_type = 'business_module' AND action IN (
            'create',
            'edit_draft',
            'validate',
            'publish',
            'activate',
            'read_draft',
            'read_history',
            'read_publication'
        ))
    );

COMMIT;
