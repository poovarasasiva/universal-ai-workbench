using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LexicalChunkIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentChunkIndex",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChunkKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentName = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    DocumentVersionNumber = table.Column<int>(type: "integer", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    EmbeddingVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsCurrent = table.Column<bool>(type: "boolean", nullable: false),
                    Visibility = table.Column<int>(type: "integer", nullable: false),
                    AllowedRoles = table.Column<List<string>>(type: "text[]", nullable: false),
                    SourceUri = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentChunkIndex", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunkIndex_DocumentId_DocumentVersionNumber",
                table: "DocumentChunkIndex",
                columns: new[] { "DocumentId", "DocumentVersionNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunkIndex_TenantId_EmbeddingVersion_IsCurrent",
                table: "DocumentChunkIndex",
                columns: new[] { "TenantId", "EmbeddingVersion", "IsCurrent" });

            // The index that makes keyword search a search rather than a scan.
            //
            // An expression index rather than a stored tsvector column, because a stored one would
            // mean modelling NpgsqlTsVector on the entity - and the entity lives in Domain, which
            // references nothing. The query uses exactly this expression, so PostgreSQL matches it
            // to the index; if the two ever drift the query still returns the right rows and
            // quietly becomes a sequential scan over every chunk in the tenant.
            migrationBuilder.Sql(
                """
                CREATE INDEX "IX_DocumentChunkIndex_Search"
                ON "DocumentChunkIndex"
                USING GIN (to_tsvector('english', "Content"));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_DocumentChunkIndex_Search";""");

            migrationBuilder.DropTable(
                name: "DocumentChunkIndex");
        }
    }
}
