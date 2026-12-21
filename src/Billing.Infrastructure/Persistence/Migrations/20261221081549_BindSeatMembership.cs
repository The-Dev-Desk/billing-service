using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BindSeatMembership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [SeatAssignments])
                    THROW 51000, 'Existing seat assignments require explicit resolution before binding Identity memberships.', 1;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "MembershipId",
                table: "SeatAssignments",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddCheckConstraint(
                name: "CK_SeatAssignments_MembershipId_NotEmpty",
                table: "SeatAssignments",
                sql: "[MembershipId] <> '00000000-0000-0000-0000-000000000000'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SeatAssignments_MembershipId_NotEmpty",
                table: "SeatAssignments");

            migrationBuilder.DropColumn(
                name: "MembershipId",
                table: "SeatAssignments");
        }
    }
}
