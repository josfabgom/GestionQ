using System;
using System.ComponentModel.DataAnnotations;
using GestionQ.Domain.Entities;

namespace GestionQ.Web.Models
{
    public class PurchaseViewModel
    {
        [Required]
        public int SupplierId { get; set; }

        public int? BranchId { get; set; }

        public PurchaseDocumentType DocumentType { get; set; } = PurchaseDocumentType.Invoice;

        public PurchasePaymentCondition PaymentCondition { get; set; } = PurchasePaymentCondition.CurrentAccount;

        /// <summary>
        /// "immediate" (stock + precios + cta cte en 1 paso), "pending" (2 pasos), "expense" (servicio/gasto sin stock)
        /// </summary>
        public string EntryMode { get; set; } = "immediate";

        public DateTime InvoiceDate { get; set; } = DateTime.Today;

        public DateTime? DueDate { get; set; }

        public string? PointOfSale { get; set; }

        public string? VoucherNumber { get; set; }

        public string? ReferenceNumber { get; set; }

        public string? VoucherLetter { get; set; }

        public int? RelatedPurchaseId { get; set; }

        public int? PurchaseOrderId { get; set; }

        public bool CostsIncludeVat { get; set; } = false;

        public decimal NetAmount { get; set; } = 0;
        public decimal ExemptAmount { get; set; } = 0;
        public decimal DiscountAmount { get; set; } = 0;
        public decimal VatAmount { get; set; } = 0;
        public decimal PerceptionsAmount { get; set; } = 0;
        public decimal InternalTaxesAmount { get; set; } = 0;
        public decimal TotalAmount { get; set; } = 0;

        public string? Notes { get; set; }

        public IFormFile? ImageFile { get; set; }

        // Pago inmediato opcional (si es Contado y se paga al cargar)
        public bool PayNow { get; set; } = false;
        public int? PaymentMethodId { get; set; }
        public string? PaymentReference { get; set; }
        public bool AffectsCentralCash { get; set; } = true;

        public string ItemsJson { get; set; } = "[]";
    }

    public class PurchaseItemInputDto
    {
        public int ProductId { get; set; }
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal VatRate { get; set; } = 21m;
        public decimal VatAmount { get; set; }
    }
}
