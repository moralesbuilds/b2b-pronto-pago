using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProntoPago.Backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDisbursementReferenceAndTreasurerMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TreasurerMode",
                table: "OutboxMessages",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisbursementReference",
                table: "Negotiations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Negotiations_DisbursementReference",
                table: "Negotiations",
                column: "DisbursementReference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Negotiations_DisbursementReference",
                table: "Negotiations");

            migrationBuilder.DropColumn(
                name: "TreasurerMode",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "DisbursementReference",
                table: "Negotiations");
        }
    }
}
