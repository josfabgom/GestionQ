using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Web.Models
{
    public class CreatePaymentReceiptViewModel
    {
        public int? SupplierId { get; set; }
        public int? BranchId { get; set; }
        public DateTime PaymentDate { get; set; } = DateTime.Today;

        [Required]
        [MaxLength(200)]
        public string Concept { get; set; } = string.Empty;

        public string? Notes { get; set; }

        public string AllocationsJson { get; set; } = "[]";
        public string LinesJson { get; set; } = "[]";
    }

    public class PaymentAllocationInputDto
    {
        public int PurchaseId { get; set; }
        public decimal AmountApplied { get; set; }
    }

    public class PaymentLineInputDto
    {
        public int PaymentMethodId { get; set; }
        public decimal Amount { get; set; }
        public string? ReferenceNumber { get; set; }
        public string? CheckNumber { get; set; }
        public string? CheckBank { get; set; }
        public DateTime? CheckDueDate { get; set; }
        public bool AffectsCentralCash { get; set; } = true;
        public string? Notes { get; set; }
    }
}
