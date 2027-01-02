using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueBarcodeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                UPDATE Products SET Barcode = NULL WHERE Barcode IS NOT NULL AND LTRIM(RTRIM(Barcode)) = '';
                UPDATE Products SET Barcode = LTRIM(RTRIM(Barcode)) WHERE Barcode IS NOT NULL AND Barcode <> LTRIM(RTRIM(Barcode));
                UPDATE ProductPresentations SET Barcode = LTRIM(RTRIM(Barcode)) WHERE Barcode IS NOT NULL AND Barcode <> LTRIM(RTRIM(Barcode));
            ");

            migrationBuilder.CreateIndex(
                name: "IX_Products_Barcode",
                table: "Products",
                column: "Barcode",
                unique: true,
                filter: "[Barcode] IS NOT NULL AND [Barcode] <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_ProductPresentations_Barcode",
                table: "ProductPresentations",
                column: "Barcode",
                unique: true,
                filter: "[Barcode] IS NOT NULL AND [Barcode] <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_Barcode",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_ProductPresentations_Barcode",
                table: "ProductPresentations");
        }
    }
}
