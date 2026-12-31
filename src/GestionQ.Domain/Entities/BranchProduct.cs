using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class BranchProduct
    {
        public int Id { get; set; }

        [Required]
        public int BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Required]
        public int ProductId { get; set; }
        public Product? Product { get; set; }

        [Display(Name = "Stock")]
        public decimal Stock { get; set; } = 0;

        [Display(Name = "Stock Mínimo")]
        public decimal MinimumStock { get; set; } = 0;

        [Display(Name = "Costo Base")]
        public decimal BaseCost { get; set; } = 0;

        [Display(Name = "Margen (%)")]
        public decimal ProfitMargin { get; set; } = 0;

        [Display(Name = "Imp. Interno")]
        public decimal InternalTax { get; set; } = 0;

        [Display(Name = "Precio Final")]
        public decimal Price { get; set; } = 0;

        [Display(Name = "Pendiente de Etiqueta")]
        public bool NeedsLabelPrint { get; set; } = false;

        [Display(Name = "Activo en Sucursal")]
        public bool IsActiveInBranch { get; set; } = true;

        public DateTime LastModified { get; set; } = DateTime.Now;

        [Timestamp]
        public byte[]? RowVersion { get; set; }
    }
}
