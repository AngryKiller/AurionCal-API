using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AurionCal.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddRefreshFailureTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ConsecutiveCredentialFailureCount",
                table: "UserRefreshStatuses",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "SuspendedUtc",
                table: "UserRefreshStatuses",
                type: "timestamp with time zone",
                nullable: true);

            // Failures recorded so far all came from "Success=false" answers, i.e. credential failures:
            // they count towards the alert and the suspension.
            migrationBuilder.Sql(
                "UPDATE \"UserRefreshStatuses\" SET \"ConsecutiveCredentialFailureCount\" = \"ConsecutiveFailureCount\" " +
                "WHERE \"LastFailureReason\" = 'Mauria returned Success=false';");

            // The alerts sent so far were not necessarily received (junk folders, mail server blocking the API):
            // every account that is failing gets a new one, with the new content and the alert in the calendar.
            // A refresh is only suspended once an alert has been sent and the grace period has passed.
            migrationBuilder.Sql(
                "UPDATE \"UserRefreshStatuses\" SET \"FailureEmailSentUtc\" = NULL WHERE \"ConsecutiveFailureCount\" > 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConsecutiveCredentialFailureCount",
                table: "UserRefreshStatuses");

            migrationBuilder.DropColumn(
                name: "SuspendedUtc",
                table: "UserRefreshStatuses");
        }
    }
}
