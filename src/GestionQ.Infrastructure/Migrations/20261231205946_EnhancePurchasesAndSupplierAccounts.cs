using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EnhancePurchasesAndSupplierAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_PaymentMethods_PaymentMethodId",
                table: "PaymentReceipts");

            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_Suppliers_SupplierId",
                table: "PaymentReceipts");

            migrationBuilder.AddColumn<string>(
                name: "BankAlias",
                table: "Suppliers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankName",
                table: "Suppliers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CbuCvu",
                table: "Suppliers",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditLimit",
                table: "Suppliers",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DefaultPaymentTermDays",
                table: "Suppliers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Suppliers",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "VoucherLetter",
                table: "Purchases",
                type: "nvarchar(2)",
                maxLength: 2,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(1)",
                oldMaxLength: 1,
                oldNullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AffectsStock",
                table: "Purchases",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "CancelReason",
                table: "Purchases",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "Purchases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CancelledByUserId",
                table: "Purchases",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CostsIncludeVat",
                table: "Purchases",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CreatedByUserId",
                table: "Purchases",
                type: "nvarchar(450)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "DocumentType",
                table: "Purchases",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "DueDate",
                table: "Purchases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExemptAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "InternalTaxesAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTime>(
                name: "InvoiceDate",
                table: "Purchases",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<decimal>(
                name: "NetAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "PaymentCondition",
                table: "Purchases",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "PerceptionsAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "PointOfSale",
                table: "Purchases",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RelatedPurchaseId",
                table: "Purchases",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "Purchases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "VoucherNumber",
                table: "Purchases",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "PurchaseItems",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPercent",
                table: "PurchaseItems",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "PurchaseItems",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatRate",
                table: "PurchaseItems",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AlterColumn<int>(
                name: "PaymentMethodId",
                table: "PaymentReceipts",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "PaymentReceipts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CancelReason",
                table: "PaymentReceipts",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "PaymentReceipts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CancelledByUserId",
                table: "PaymentReceipts",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaymentDate",
                table: "PaymentReceipts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "PaymentReceipts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "UnallocatedAmount",
                table: "PaymentReceipts",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "PaymentReceiptAllocations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PaymentReceiptId = table.Column<int>(type: "int", nullable: false),
                    PurchaseId = table.Column<int>(type: "int", nullable: false),
                    AmountApplied = table.Column<decimal>(type: "decimal(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentReceiptAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentReceiptAllocations_PaymentReceipts_PaymentReceiptId",
                        column: x => x.PaymentReceiptId,
                        principalTable: "PaymentReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PaymentReceiptAllocations_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentReceiptLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PaymentReceiptId = table.Column<int>(type: "int", nullable: false),
                    PaymentMethodId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ReferenceNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CheckNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    CheckBank = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CheckDueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CheckStatus = table.Column<int>(type: "int", nullable: false),
                    CheckClearedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    AffectsCentralCash = table.Column<bool>(type: "bit", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentReceiptLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentReceiptLines_PaymentMethods_PaymentMethodId",
                        column: x => x.PaymentMethodId,
                        principalTable: "PaymentMethods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentReceiptLines_PaymentReceipts_PaymentReceiptId",
                        column: x => x.PaymentReceiptId,
                        principalTable: "PaymentReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SupplierAccountAdjustments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SupplierId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: true),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Concept = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierAccountAdjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierAccountAdjustments_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SupplierAccountAdjustments_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierAccountAdjustments_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_CreatedByUserId",
                table: "Purchases",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_RelatedPurchaseId",
                table: "Purchases",
                column: "RelatedPurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceipts_BranchId",
                table: "PaymentReceipts",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceiptAllocations_PaymentReceiptId",
                table: "PaymentReceiptAllocations",
                column: "PaymentReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceiptAllocations_PurchaseId",
                table: "PaymentReceiptAllocations",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceiptLines_PaymentMethodId",
                table: "PaymentReceiptLines",
                column: "PaymentMethodId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceiptLines_PaymentReceiptId",
                table: "PaymentReceiptLines",
                column: "PaymentReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAccountAdjustments_BranchId",
                table: "SupplierAccountAdjustments",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAccountAdjustments_SupplierId",
                table: "SupplierAccountAdjustments",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierAccountAdjustments_UserId",
                table: "SupplierAccountAdjustments",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_Branches_BranchId",
                table: "PaymentReceipts",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_PaymentMethods_PaymentMethodId",
                table: "PaymentReceipts",
                column: "PaymentMethodId",
                principalTable: "PaymentMethods",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_Suppliers_SupplierId",
                table: "PaymentReceipts",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Purchases_AspNetUsers_CreatedByUserId",
                table: "Purchases",
                column: "CreatedByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Purchases_Purchases_RelatedPurchaseId",
                table: "Purchases",
                column: "RelatedPurchaseId",
                principalTable: "Purchases",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_Branches_BranchId",
                table: "PaymentReceipts");

            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_PaymentMethods_PaymentMethodId",
                table: "PaymentReceipts");

            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_Suppliers_SupplierId",
                table: "PaymentReceipts");

            migrationBuilder.DropForeignKey(
                name: "FK_Purchases_AspNetUsers_CreatedByUserId",
                table: "Purchases");

            migrationBuilder.DropForeignKey(
                name: "FK_Purchases_Purchases_RelatedPurchaseId",
                table: "Purchases");

            migrationBuilder.DropTable(
                name: "PaymentReceiptAllocations");

            migrationBuilder.DropTable(
                name: "PaymentReceiptLines");

            migrationBuilder.DropTable(
                name: "SupplierAccountAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_Purchases_CreatedByUserId",
                table: "Purchases");

            migrationBuilder.DropIndex(
                name: "IX_Purchases_RelatedPurchaseId",
                table: "Purchases");

            migrationBuilder.DropIndex(
                name: "IX_PaymentReceipts_BranchId",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "BankAlias",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "BankName",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "CbuCvu",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "CreditLimit",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "DefaultPaymentTermDays",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "AffectsStock",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CancelReason",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CancelledByUserId",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CostsIncludeVat",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "DiscountAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "DocumentType",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "DueDate",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "ExemptAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "InternalTaxesAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "InvoiceDate",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "NetAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "PaymentCondition",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "PerceptionsAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "PointOfSale",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "RelatedPurchaseId",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "VoucherNumber",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "PurchaseItems");

            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                table: "PurchaseItems");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "PurchaseItems");

            migrationBuilder.DropColumn(
                name: "VatRate",
                table: "PurchaseItems");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "CancelReason",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "CancelledByUserId",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "PaymentDate",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "UnallocatedAmount",
                table: "PaymentReceipts");

            migrationBuilder.AlterColumn<string>(
                name: "VoucherLetter",
                table: "Purchases",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(2)",
                oldMaxLength: 2,
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "PaymentMethodId",
                table: "PaymentReceipts",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_PaymentMethods_PaymentMethodId",
                table: "PaymentReceipts",
                column: "PaymentMethodId",
                principalTable: "PaymentMethods",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_Suppliers_SupplierId",
                table: "PaymentReceipts",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id");
        }
    }
}
