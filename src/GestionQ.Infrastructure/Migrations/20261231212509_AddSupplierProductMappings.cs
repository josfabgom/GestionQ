using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSupplierProductMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SupplierProductMappings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SupplierId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    SupplierSku = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    SupplierDescriptionNormalized = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true),
                    UnitsPerPack = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierProductMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierProductMappings_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SupplierProductMappings_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierProductMappings_ProductId",
                table: "SupplierProductMappings",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierProductMappings_SupplierId_SupplierSku",
                table: "SupplierProductMappings",
                columns: new[] { "SupplierId", "SupplierSku" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupplierProductMappings");
        }
    }
}
