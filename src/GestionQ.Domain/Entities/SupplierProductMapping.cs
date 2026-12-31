using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    /// <summary>
    /// Recuerda la correspondencia entre el código/descripción de la factura de un proveedor
    /// y un producto interno de GestionQ (incluyendo factor de conversión de bulto a unidad).
    /// </summary>
    public class SupplierProductMapping
    {
        public int Id { get; set; }

        [Required]
        public int SupplierId { get; set; }
        public Supplier? Supplier { get; set; }

        [Required]
        public int ProductId { get; set; }
        public Product? Product { get; set; }

        [StringLength(60)]
        public string? SupplierSku { get; set; }

        [StringLength(250)]
        public string? SupplierDescriptionNormalized { get; set; }

        /// <summary>
        /// Unidades internas por cada unidad facturada (ej. 1 caja = 12 unidades -> UnitsPerPack = 12).
        /// </summary>
        public decimal UnitsPerPack { get; set; } = 1m;

        public DateTime LastUsedAt { get; set; } = DateTime.Now;
    }
}
