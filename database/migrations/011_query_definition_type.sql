-- R2-DEC-09: QueryDefinition is a first-class immutable Definition snapshot.
-- Keep the type whitelist in sync with DefinitionContractConstants and the definition envelope schema.
BEGIN;

ALTER TABLE definition.definition
    DROP CONSTRAINT IF EXISTS ck_definition_type;

ALTER TABLE definition.definition
    ADD CONSTRAINT ck_definition_type
    CHECK (definition_type IN ('application', 'entity', 'relationship', 'query_definition'));

COMMIT;
