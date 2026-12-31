using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class Supplier
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "El nombre del proveedor es requerido")]
        [StringLength(100)]
        [Display(Name = "Nombre / Razón Social")]
        public string Name { get; set; } = string.Empty;

        [StringLength(20)]
        [Display(Name = "CUIT/CUIL")]
        public string? TaxId { get; set; }

        [StringLength(100)]
        [Display(Name = "Persona de Contacto")]
        public string? ContactPerson { get; set; }

        [StringLength(100)]
        [Display(Name = "Localidad")]
        public string? City { get; set; }

        [StringLength(100)]
        [Display(Name = "Dirección")]
        public string? Address { get; set; }

        [StringLength(50)]
        [Display(Name = "Teléfono")]
        public string? Phone { get; set; }

        [StringLength(100)]
        [Display(Name = "Email")]
        public string? Email { get; set; }

        [Display(Name = "Condición IVA")]
        public int? TaxConditionId { get; set; }
        public TaxCondition? TaxCondition { get; set; }

        [StringLength(100)]
        [Display(Name = "Banco")]
        public string? BankName { get; set; }

        [StringLength(40)]
        [Display(Name = "CBU / CVU")]
        public string? CbuCvu { get; set; }

        [StringLength(100)]
        [Display(Name = "Alias Bancario")]
        public string? BankAlias { get; set; }

        [Display(Name = "Plazo de Pago Habitual (días)")]
        [Range(0, 365)]
        public int DefaultPaymentTermDays { get; set; } = 0;

        [Display(Name = "Límite de Crédito")]
        public decimal? CreditLimit { get; set; }

        [StringLength(500)]
        [Display(Name = "Observaciones")]
        public string? Notes { get; set; }

        public bool IsActive { get; set; } = true;

        public decimal Balance { get; set; } = 0;

        [Display(Name = "Cliente Vinculado")]
        public int? LinkedCustomerId { get; set; }
        public Customer? LinkedCustomer { get; set; }

        public ICollection<Purchase> Purchases { get; set; } = new List<Purchase>();
        public ICollection<SupplierPayment> Payments { get; set; } = new List<SupplierPayment>();
        public ICollection<PaymentReceipt> PaymentReceipts { get; set; } = new List<PaymentReceipt>();
        public ICollection<SupplierAccountAdjustment> Adjustments { get; set; } = new List<SupplierAccountAdjustment>();
    }
}
