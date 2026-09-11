-- Least-privilege role used by AI data-analysis tools. The model-facing query path never
-- receives credentials that can write, so an injected query cannot mutate data even if it
-- escapes every other guardrail.
CREATE ROLE workbench_readonly WITH LOGIN PASSWORD 'workbench_readonly';

GRANT CONNECT ON DATABASE workbench TO workbench_readonly;
GRANT USAGE ON SCHEMA public TO workbench_readonly;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO workbench_readonly;

-- Applies to tables created later by EF Core migrations.
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO workbench_readonly;
