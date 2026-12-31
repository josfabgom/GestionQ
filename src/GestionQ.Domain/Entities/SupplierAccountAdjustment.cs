using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class SupplierAccountAdjustment
    {
        public int Id { get; set; }

        [Required]
        public int SupplierId { get; set; }
        public Supplier? Supplier { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Required]
        [Display(Name = "Fecha")]
        public DateTime Date { get; set; } = DateTime.Today;

        [Required]
        [Display(Name = "Tipo de Ajuste")]
        public SupplierAdjustmentType Type { get; set; } = SupplierAdjustmentType.InitialBalance;

        [Required]
        [Range(0.01, double.MaxValue, ErrorMessage = "El monto debe ser mayor a 0")]
        [Display(Name = "Monto")]
        public decimal Amount { get; set; }

        [Required]
        [MaxLength(250)]
        [Display(Name = "Concepto")]
        public string Concept { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Notes { get; set; }

        public string? UserId { get; set; }
        public IdentityUser? User { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    public enum SupplierAdjustmentType
    {
        InitialBalance = 0, // Saldo inicial a favor del proveedor (suma deuda)
        Debit = 1,          // Cargo / ajuste que aumenta deuda al proveedor
        Credit = 2          // Bonificación / saldo inicial a favor nuestro (resta deuda)
    }
}
