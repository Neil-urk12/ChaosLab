using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropEndpointPatternScores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_EndpointResults_Scores",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "CircuitBreakerScore",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "FallbackScore",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "Grade",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "IdempotencyScore",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "RetryScore",
                table: "EndpointResults");

            migrationBuilder.DropColumn(
                name: "TimeoutScore",
                table: "EndpointResults");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EndpointResults_Scores",
                table: "EndpointResults",
                sql: "\"OverallScore\" BETWEEN 0 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_EndpointResults_Scores",
                table: "EndpointResults");

            migrationBuilder.AddColumn<decimal>(
                name: "CircuitBreakerScore",
                table: "EndpointResults",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FallbackScore",
                table: "EndpointResults",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Grade",
                table: "EndpointResults",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "IdempotencyScore",
                table: "EndpointResults",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RetryScore",
                table: "EndpointResults",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TimeoutScore",
                table: "EndpointResults",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_EndpointResults_Scores",
                table: "EndpointResults",
                sql: "\"RetryScore\" BETWEEN 0 AND 100 AND \"TimeoutScore\" BETWEEN 0 AND 100 AND \"CircuitBreakerScore\" BETWEEN 0 AND 100 AND \"FallbackScore\" BETWEEN 0 AND 100 AND \"IdempotencyScore\" BETWEEN 0 AND 100 AND \"OverallScore\" BETWEEN 0 AND 100");
        }
    }
}
