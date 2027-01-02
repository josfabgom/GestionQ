using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class CustomerPaymentReceipt
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(20)]
        [Display(Name = "Nro. Recibo")]
        public string ReceiptNumber { get; set; } = string.Empty;

        [Required]
        public DateTime Date { get; set; } = DateTime.Now;

        [Display(Name = "Fecha de Cobro")]
        public DateTime PaymentDate { get; set; } = DateTime.Today;

        [Required]
        [Range(0.01, double.MaxValue)]
        public decimal Amount { get; set; }

        public decimal UnallocatedAmount { get; set; } = 0;

        [Required]
        [MaxLength(250)]
        public string Concept { get; set; } = string.Empty;

        [Required]
        public int CustomerId { get; set; }
        public Customer? Customer { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        public int? PaymentMethodId { get; set; }
        public PaymentMethod? PaymentMethod { get; set; }

        [MaxLength(100)]
        public string? ReferenceNumber { get; set; }

        public bool AffectsCentralCash { get; set; } = true;

        [MaxLength(500)]
        public string? Notes { get; set; }

        public CustomerPaymentReceiptStatus Status { get; set; } = CustomerPaymentReceiptStatus.Active;
        public DateTime? CancelledAt { get; set; }
        [MaxLength(300)]
        public string? CancelReason { get; set; }
        public string? CancelledByUserId { get; set; }

        public string? UserId { get; set; }
        public IdentityUser? User { get; set; }

        public ICollection<CustomerPaymentAllocation> Allocations { get; set; } = new List<CustomerPaymentAllocation>();
    }

    public enum CustomerPaymentReceiptStatus
    {
        Active = 0,
        Cancelled = 1
    }

    public class CustomerPaymentAllocation
    {
        public int Id { get; set; }

        [Required]
        public int CustomerPaymentReceiptId { get; set; }
        public CustomerPaymentReceipt? CustomerPaymentReceipt { get; set; }

        [Required]
        public int SaleId { get; set; }
        public Sale? Sale { get; set; }

        [Required]
        public decimal AmountApplied { get; set; }
    }
}
