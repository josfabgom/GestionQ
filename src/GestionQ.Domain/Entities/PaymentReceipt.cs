using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class PaymentReceipt
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(20)]
        [Display(Name = "Nro. Recibo / OP")]
        public string ReceiptNumber { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Fecha de Registro")]
        public DateTime Date { get; set; } = DateTime.Now;

        [Display(Name = "Fecha de Pago")]
        public DateTime PaymentDate { get; set; } = DateTime.Today;

        [Required]
        [Range(0.01, double.MaxValue, ErrorMessage = "El monto debe ser mayor a 0")]
        [Display(Name = "Monto")]
        public decimal Amount { get; set; }

        [Display(Name = "Anticipo / Sin Imputar")]
        public decimal UnallocatedAmount { get; set; } = 0;

        [Required]
        [MaxLength(200)]
        [Display(Name = "Concepto")]
        public string Concept { get; set; } = string.Empty;

        [Display(Name = "Proveedor (Opcional)")]
        public int? SupplierId { get; set; }
        public Supplier? Supplier { get; set; }

        public int? PurchaseId { get; set; }
        public Purchase? Purchase { get; set; }

        [Display(Name = "Sucursal")]
        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Display(Name = "Medio de Pago Principal")]
        public int? PaymentMethodId { get; set; }
        public PaymentMethod? PaymentMethod { get; set; }

        [MaxLength(100)]
        public string? ReferenceNumber { get; set; }

        [MaxLength(50)]
        public string? CheckNumber { get; set; }

        [MaxLength(100)]
        public string? CheckBank { get; set; }

        public DateTime? CheckDueDate { get; set; }

        public string? Notes { get; set; }

        public PaymentReceiptStatus Status { get; set; } = PaymentReceiptStatus.Active;
        public DateTime? CancelledAt { get; set; }
        [MaxLength(300)]
        public string? CancelReason { get; set; }
        public string? CancelledByUserId { get; set; }

        public string? UserId { get; set; }
        public IdentityUser? User { get; set; }

        public ICollection<PaymentReceiptAllocation> Allocations { get; set; } = new List<PaymentReceiptAllocation>();
        public ICollection<PaymentReceiptLine> Lines { get; set; } = new List<PaymentReceiptLine>();
    }

    public enum PaymentReceiptStatus
    {
        Active = 0,
        Cancelled = 1
    }

    public enum CheckClearingStatus
    {
        None = 0,
        Pending = 1,
        Cleared = 2,
        Bounced = 3
    }

    public class PaymentReceiptAllocation
    {
        public int Id { get; set; }

        [Required]
        public int PaymentReceiptId { get; set; }
        public PaymentReceipt? PaymentReceipt { get; set; }

        [Required]
        public int PurchaseId { get; set; }
        public Purchase? Purchase { get; set; }

        [Required]
        public decimal AmountApplied { get; set; }
    }

    public class PaymentReceiptLine
    {
        public int Id { get; set; }

        [Required]
        public int PaymentReceiptId { get; set; }
        public PaymentReceipt? PaymentReceipt { get; set; }

        [Required]
        public int PaymentMethodId { get; set; }
        public PaymentMethod? PaymentMethod { get; set; }

        [Required]
        public decimal Amount { get; set; }

        [MaxLength(100)]
        public string? ReferenceNumber { get; set; }

        [MaxLength(50)]
        public string? CheckNumber { get; set; }

        [MaxLength(100)]
        public string? CheckBank { get; set; }

        public DateTime? CheckDueDate { get; set; }

        public CheckClearingStatus CheckStatus { get; set; } = CheckClearingStatus.None;
        public DateTime? CheckClearedAt { get; set; }

        public bool AffectsCentralCash { get; set; } = true;

        [MaxLength(200)]
        public string? Notes { get; set; }
    }
}
