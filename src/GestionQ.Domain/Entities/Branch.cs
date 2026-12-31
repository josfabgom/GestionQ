using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class Branch
    {
        public int Id { get; set; }

        [Required]
        [StringLength(20)]
        [Display(Name = "Código de Sucursal")]
        public string Code { get; set; } = string.Empty;

        [Required]
        [StringLength(120)]
        [Display(Name = "Nombre de Sucursal")]
        public string Name { get; set; } = string.Empty;

        [StringLength(120)]
        [Display(Name = "Nombre de Fantasía")]
        public string? FantasyName { get; set; }

        [StringLength(20)]
        [Display(Name = "Color Identificador")]
        public string BadgeColor { get; set; } = "#3b82f6";

        [StringLength(200)]
        [Display(Name = "Domicilio")]
        public string? Address { get; set; }

        [StringLength(100)]
        [Display(Name = "Ciudad / Localidad")]
        public string? City { get; set; }

        [StringLength(50)]
        [Display(Name = "Teléfono")]
        public string? Phone { get; set; }

        [StringLength(120)]
        [Display(Name = "Email")]
        public string? Email { get; set; }

        [Display(Name = "Es Casa Central")]
        public bool IsMainBranch { get; set; } = false;

        [Display(Name = "Solo Depósito (Sin Ventas)")]
        public bool IsWarehouseOnly { get; set; } = false;

        [Display(Name = "Activa")]
        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<PointOfSale> PointsOfSale { get; set; } = new List<PointOfSale>();
        public ICollection<BranchProduct> BranchProducts { get; set; } = new List<BranchProduct>();
        public ICollection<BranchPresentationPrice> BranchPresentationPrices { get; set; } = new List<BranchPresentationPrice>();
        public ICollection<UserBranch> UserBranches { get; set; } = new List<UserBranch>();
    }
}
