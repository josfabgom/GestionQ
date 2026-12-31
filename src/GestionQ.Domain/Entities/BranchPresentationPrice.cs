using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class BranchPresentationPrice
    {
        public int Id { get; set; }

        [Required]
        public int BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Required]
        public int ProductPresentationId { get; set; }
        public ProductPresentation? ProductPresentation { get; set; }

        [Display(Name = "Precio Final")]
        public decimal? Price { get; set; }

        [Display(Name = "Margen (%)")]
        public decimal? ProfitMargin { get; set; }

        [Display(Name = "Pendiente de Etiqueta")]
        public bool NeedsLabelPrint { get; set; } = false;

        public DateTime LastModified { get; set; } = DateTime.Now;
    }
}
