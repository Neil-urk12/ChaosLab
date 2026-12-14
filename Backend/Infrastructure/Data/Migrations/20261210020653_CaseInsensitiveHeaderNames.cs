using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaseInsensitiveHeaderNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EnvironmentHeaders_EnvironmentId_Name",
                table: "EnvironmentHeaders");

            migrationBuilder.CreateIndex(
                name: "IX_EnvironmentHeaders_EnvironmentId",
                table: "EnvironmentHeaders",
                column: "EnvironmentId");

            // HTTP header names ignore case, so "X-Tenant" and "x-tenant" would be sent as one header with both values.
            // Fails, and the migration rolls back, when an environment already has two such headers: remove one first.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX "IX_EnvironmentHeaders_EnvironmentId_LowerName"
                ON "EnvironmentHeaders" ("EnvironmentId", lower("Name"));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX "IX_EnvironmentHeaders_EnvironmentId_LowerName";""");

            migrationBuilder.DropIndex(
                name: "IX_EnvironmentHeaders_EnvironmentId",
                table: "EnvironmentHeaders");

            migrationBuilder.CreateIndex(
                name: "IX_EnvironmentHeaders_EnvironmentId_Name",
                table: "EnvironmentHeaders",
                columns: new[] { "EnvironmentId", "Name" },
                unique: true);
        }
    }
}
