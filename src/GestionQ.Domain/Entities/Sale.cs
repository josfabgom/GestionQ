using System;
using System.Collections.Generic;

namespace GestionQ.Domain.Entities
{
    public class Sale
    {
        public int Id { get; set; }
        public Guid GlobalId { get; set; } = Guid.NewGuid();
        public bool IsSynced { get; set; } = true; // Por defecto true en el servidor, false en la caja local
        public DateTime? SyncedAt { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal SubTotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal PaymentDiscountAmount { get; set; } = 0;

        public string? UserId { get; set; }
        public Microsoft.AspNetCore.Identity.IdentityUser? User { get; set; }

        public int? CashRegisterId { get; set; }
        public CashRegister? CashRegister { get; set; }

        public int? PointOfSaleId { get; set; }
        public PointOfSale? PointOfSale { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        /// <summary>
        /// Número de ticket correlativo emitido por la Caja POS local (SQLite).
        /// Si es null (venta web o histórica), FormattedTicketNumber usa Id.
        /// </summary>
        public int? PosTicketNumber { get; set; }

        public string FormattedTicketNumber => $"{(PointOfSale?.PosNumber ?? 0):D5}-{(PosTicketNumber ?? Id):D8}";

        public ElectronicInvoice? ElectronicInvoice { get; set; }

        public bool IsCancelled { get; set; } = false;
        public DateTime? CancellationDate { get; set; }

        public bool RequestElectronicInvoice { get; set; } = false;

        public ICollection<SaleItem> Items { get; set; } = new List<SaleItem>();
        public List<SalePayment> Payments { get; set; } = new();
    }

    public class SaleItem
    {
        public int Id { get; set; }
        public int SaleId { get; set; }
        public Sale? Sale { get; set; }

        public int ProductId { get; set; }
        public Product? Product { get; set; }

        public int? PresentationId { get; set; }
        public ProductPresentation? Presentation { get; set; }

        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal DiscountAmount { get; set; } = 0;

        [System.ComponentModel.DataAnnotations.StringLength(150)]
        public string? CustomName { get; set; }
    }

    public class SalePayment
    {
        public int Id { get; set; }
        public int SaleId { get; set; }
        public Sale? Sale { get; set; }

        public int PaymentMethodId { get; set; }
        public PaymentMethod? PaymentMethod { get; set; }

        public decimal Amount { get; set; }
        public string? TransactionReference { get; set; }
    }
}
