using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class CustomerAccountAdjustment
    {
        public int Id { get; set; }

        [Required]
        public int CustomerId { get; set; }
        public Customer? Customer { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Required]
        public DateTime Date { get; set; } = DateTime.Today;

        [Required]
        public CustomerAdjustmentType Type { get; set; } = CustomerAdjustmentType.Debit;

        [Required]
        [Range(0.01, double.MaxValue)]
        public decimal Amount { get; set; }

        [Required]
        [MaxLength(250)]
        public string Concept { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Notes { get; set; }

        public string? UserId { get; set; }
        public IdentityUser? User { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    public enum CustomerAdjustmentType
    {
        InitialDebt = 0, // Saldo inicial adeudado por el cliente (resta Balance)
        Debit = 1,       // Cargo / interés / ajuste que aumenta deuda del cliente (resta Balance)
        Credit = 2       // Bonificación / nota de crédito / saldo a favor del cliente (suma Balance)
    }
}
