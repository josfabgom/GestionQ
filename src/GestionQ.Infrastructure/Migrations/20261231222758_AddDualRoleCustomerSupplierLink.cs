using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDualRoleCustomerSupplierLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LinkedCustomerId",
                table: "Suppliers",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_LinkedCustomerId",
                table: "Suppliers",
                column: "LinkedCustomerId",
                unique: true,
                filter: "[LinkedCustomerId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Suppliers_Customers_LinkedCustomerId",
                table: "Suppliers",
                column: "LinkedCustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Suppliers_Customers_LinkedCustomerId",
                table: "Suppliers");

            migrationBuilder.DropIndex(
                name: "IX_Suppliers_LinkedCustomerId",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "LinkedCustomerId",
                table: "Suppliers");
        }
    }
}
