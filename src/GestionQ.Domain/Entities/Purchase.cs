using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class Purchase
    {
        public int Id { get; set; }

        [Required]
        [Display(Name = "Fecha de Carga / Recepción")]
        public DateTime Date { get; set; } = DateTime.Now;

        [Display(Name = "Fecha de Factura")]
        public DateTime InvoiceDate { get; set; } = DateTime.Today;

        [Display(Name = "Fecha de Vencimiento")]
        public DateTime? DueDate { get; set; }

        [Required]
        [Display(Name = "Proveedor")]
        public int SupplierId { get; set; }
        public Supplier? Supplier { get; set; }

        [Display(Name = "Tipo de Comprobante")]
        public PurchaseDocumentType DocumentType { get; set; } = PurchaseDocumentType.Invoice;

        [Display(Name = "Condición de Pago")]
        public PurchasePaymentCondition PaymentCondition { get; set; } = PurchasePaymentCondition.CurrentAccount;

        [StringLength(10)]
        [Display(Name = "Punto de Venta")]
        public string? PointOfSale { get; set; }

        [StringLength(20)]
        [Display(Name = "Número")]
        public string? VoucherNumber { get; set; }

        [StringLength(50)]
        [Display(Name = "Nro. Factura / Remito")]
        public string? ReferenceNumber { get; set; }

        [StringLength(2)]
        [Display(Name = "Letra")]
        public string? VoucherLetter { get; set; }

        public int? RelatedPurchaseId { get; set; }
        public Purchase? RelatedPurchase { get; set; }

        [Display(Name = "Afecta Stock")]
        public bool AffectsStock { get; set; } = true;

        [Display(Name = "Costos incluyen IVA")]
        public bool CostsIncludeVat { get; set; } = false;

        public string? ImageUrl { get; set; }

        public decimal NetAmount { get; set; } = 0;
        public decimal ExemptAmount { get; set; } = 0;
        public decimal DiscountAmount { get; set; } = 0;
        public decimal VatAmount { get; set; } = 0;
        public decimal PerceptionsAmount { get; set; } = 0;
        public decimal InternalTaxesAmount { get; set; } = 0;

        public decimal TotalAmount { get; set; }
        public decimal PaidAmount { get; set; } = 0;

        public string? Notes { get; set; }
        public PurchaseStatus Status { get; set; } = PurchaseStatus.Received;

        [Display(Name = "Sucursal Destino")]
        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        public string? CreatedByUserId { get; set; }
        public IdentityUser? CreatedByUser { get; set; }

        public DateTime? CancelledAt { get; set; }
        [StringLength(300)]
        public string? CancelReason { get; set; }
        public string? CancelledByUserId { get; set; }

        public ICollection<PurchaseItem> Items { get; set; } = new List<PurchaseItem>();
        public ICollection<PaymentReceiptAllocation> PaymentAllocations { get; set; } = new List<PaymentReceiptAllocation>();

        [NotMapped]
        public decimal PendingAmount =>
            DocumentType == PurchaseDocumentType.CreditNote || Status == PurchaseStatus.Cancelled
                ? 0m
                : Math.Max(0m, TotalAmount - PaidAmount);

        [NotMapped]
        public PurchasePaymentStatus PaymentStatus
        {
            get
            {
                if (Status == PurchaseStatus.Cancelled || DocumentType == PurchaseDocumentType.CreditNote)
                    return PurchasePaymentStatus.Paid;
                if (TotalAmount <= 0 || PaidAmount >= TotalAmount - 0.005m)
                    return PurchasePaymentStatus.Paid;
                if (PaidAmount > 0.005m)
                    return PurchasePaymentStatus.Partial;
                return PurchasePaymentStatus.Unpaid;
            }
        }

        [NotMapped]
        public bool IsOverdue =>
            Status == PurchaseStatus.Received &&
            DocumentType != PurchaseDocumentType.CreditNote &&
            DueDate.HasValue &&
            DueDate.Value.Date < DateTime.Today &&
            PendingAmount > 0.01m;

        [NotMapped]
        public string DocumentTypeShortLabel => DocumentType switch
        {
            PurchaseDocumentType.Invoice => "FC",
            PurchaseDocumentType.CreditNote => "NC",
            PurchaseDocumentType.DebitNote => "ND",
            PurchaseDocumentType.DeliveryNote => "REM",
            PurchaseDocumentType.Receipt => "COMP",
            _ => "FC"
        };

        [NotMapped]
        public string DocumentTypeLabel => DocumentType switch
        {
            PurchaseDocumentType.Invoice => "Factura",
            PurchaseDocumentType.CreditNote => "Nota de Crédito",
            PurchaseDocumentType.DebitNote => "Nota de Débito",
            PurchaseDocumentType.DeliveryNote => "Remito",
            PurchaseDocumentType.Receipt => "Comprobante",
            _ => "Factura"
        };
    }

    public enum PurchaseStatus
    {
        Draft,
        Pending,
        Received,
        Cancelled
    }

    public enum PurchaseDocumentType
    {
        Invoice = 0,
        CreditNote = 1,
        DebitNote = 2,
        DeliveryNote = 3,
        Receipt = 4
    }

    public enum PurchasePaymentCondition
    {
        CurrentAccount = 0,
        Cash = 1
    }

    public enum PurchasePaymentStatus
    {
        Unpaid = 0,
        Partial = 1,
        Paid = 2
    }

    public class PurchaseItem
    {
        public int Id { get; set; }

        public int PurchaseId { get; set; }
        public Purchase? Purchase { get; set; }

        [Required]
        public int ProductId { get; set; }
        public Product? Product { get; set; }

        [StringLength(200)]
        public string? Description { get; set; }

        [Required]
        [Display(Name = "Cant. Pedida")]
        public decimal Quantity { get; set; }

        [Display(Name = "Cant. Recibida")]
        public decimal? ReceivedQuantity { get; set; }

        [Required]
        public decimal UnitCost { get; set; }

        public decimal DiscountPercent { get; set; } = 0;

        public decimal VatRate { get; set; } = 21;

        public decimal VatAmount { get; set; } = 0;

        public decimal? PreviousUnitCost { get; set; }
        public decimal? PreviousSalePrice { get; set; }

        [NotMapped]
        public decimal SubTotal
        {
            get
            {
                decimal qty = ReceivedQuantity ?? Quantity;
                decimal gross = qty * UnitCost;
                return Math.Round(gross * (1m - (DiscountPercent / 100m)), 2);
            }
        }
    }
}
