using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class PurchaseOrder
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(25)]
        public string OrderNumber { get; set; } = string.Empty;

        [Required]
        public int SupplierId { get; set; }
        public Supplier? Supplier { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        [Required]
        public DateTime OrderDate { get; set; } = DateTime.Today;

        public DateTime? ExpectedDate { get; set; }

        public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;

        public decimal TotalEstimated { get; set; } = 0;

        [MaxLength(600)]
        public string? Notes { get; set; }

        public int? ConvertedPurchaseId { get; set; }
        public Purchase? ConvertedPurchase { get; set; }

        public string? CreatedByUserId { get; set; }
        public IdentityUser? CreatedByUser { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? SentAt { get; set; }

        public ICollection<PurchaseOrderItem> Items { get; set; } = new List<PurchaseOrderItem>();
    }

    public enum PurchaseOrderStatus
    {
        Draft = 0,
        Sent = 1,
        Converted = 2,
        Cancelled = 3
    }

    public class PurchaseOrderItem
    {
        public int Id { get; set; }

        [Required]
        public int PurchaseOrderId { get; set; }
        public PurchaseOrder? PurchaseOrder { get; set; }

        [Required]
        public int ProductId { get; set; }
        public Product? Product { get; set; }

        [MaxLength(200)]
        public string? Description { get; set; }

        [Required]
        public decimal Quantity { get; set; }

        public decimal EstimatedUnitCost { get; set; }

        [NotMapped]
        public decimal SubTotal => Math.Round(Quantity * EstimatedUnitCost, 2);
    }
}
