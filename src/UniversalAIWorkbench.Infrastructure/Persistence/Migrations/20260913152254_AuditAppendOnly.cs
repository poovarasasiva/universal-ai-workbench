using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Makes the audit trail append-only in the database rather than by application convention.
    ///
    /// Until now nothing stopped an UPDATE or DELETE on "AuditRecords" except that no code wrote
    /// one. That is a real gap: the audit trail is the evidence that every other control worked,
    /// so an attacker who reaches the database with the application's own credentials can erase the
    /// record of what they did. A control nobody can check afterwards is not much of a control.
    ///
    /// A trigger rather than a REVOKE, because the application connects as the table's owner and
    /// grants do not restrict an owner. The trigger applies to everyone, owner included.
    ///
    /// It is not tamper-proof and is not claimed to be. Anyone who can DROP the trigger can defeat
    /// it, and a superuser can always use session_replication_role. What it does is make tampering
    /// a deliberate, separate act that leaves its own trace in the schema - rather than something a
    /// single stray UPDATE accomplishes. Genuine immutability needs an append-only store or an
    /// external log shipped off this host, which is a deployment decision rather than a migration.
    ///
    /// DELETE is blocked too, not only UPDATE. Retention is real and eventually someone must purge
    /// old records, but that is an administrative operation performed deliberately - documented in
    /// docs/threat-model.md - and not something the application should be able to do by accident.
    /// </summary>
    public partial class AuditAppendOnly : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION workbench_audit_is_append_only()
                RETURNS TRIGGER AS $$
                BEGIN
                    RAISE EXCEPTION
                        'AuditRecords is append-only: % is not permitted on this table.', TG_OP
                        USING ERRCODE = 'insufficient_privilege',
                              HINT = 'Audit records are evidence. Purging for retention is an '
                                     'administrative operation: disable this trigger explicitly, '
                                     'inside a transaction, and re-enable it.';
                END;
                $$ LANGUAGE plpgsql;
                """);

            // BEFORE rather than AFTER: the statement must never touch a row at all, and an AFTER
            // trigger fires once the change has already been made and is only rolled back.
            //
            // FOR EACH STATEMENT rather than FOR EACH ROW, so "DELETE FROM AuditRecords" is
            // rejected once instead of once per row - the difference between an immediate error
            // and a long scan that fails at the end.
            migrationBuilder.Sql(
                """
                CREATE TRIGGER audit_records_append_only
                BEFORE UPDATE OR DELETE ON "AuditRecords"
                FOR EACH STATEMENT
                EXECUTE FUNCTION workbench_audit_is_append_only();
                """);

            // TRUNCATE bypasses row and statement triggers for UPDATE/DELETE entirely, so it needs
            // its own. Without this the table can be emptied in one statement, which is precisely
            // the thing being prevented.
            migrationBuilder.Sql(
                """
                CREATE TRIGGER audit_records_no_truncate
                BEFORE TRUNCATE ON "AuditRecords"
                FOR EACH STATEMENT
                EXECUTE FUNCTION workbench_audit_is_append_only();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP TRIGGER IF EXISTS audit_records_no_truncate ON "AuditRecords";""");

            migrationBuilder.Sql(
                """DROP TRIGGER IF EXISTS audit_records_append_only ON "AuditRecords";""");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS workbench_audit_is_append_only();");
        }
    }
}
