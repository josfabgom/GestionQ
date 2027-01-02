using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class Quote
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(25)]
        public string QuoteNumber { get; set; } = string.Empty;

        [Required]
        public DateTime Date { get; set; } = DateTime.Now;

        [Required]
        public DateTime ValidUntil { get; set; } = DateTime.Today.AddDays(15);

        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }

        [Required]
        [MaxLength(150)]
        public string CustomerName { get; set; } = "Consumidor Final";

        [MaxLength(150)]
        public string? CustomerEmail { get; set; }

        [MaxLength(60)]
        public string? CustomerPhone { get; set; }

        [MaxLength(30)]
        public string? CustomerCuit { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        public decimal SubTotal { get; set; } = 0;
        public decimal DiscountPercent { get; set; } = 0;
        public decimal DiscountAmount { get; set; } = 0;
        public decimal TotalAmount { get; set; } = 0;

        [MaxLength(800)]
        public string? Notes { get; set; }

        public QuoteStatus Status { get; set; } = QuoteStatus.Draft;

        public int? ConvertedSaleId { get; set; }
        public Sale? ConvertedSale { get; set; }

        public string? CreatedByUserId { get; set; }
        public IdentityUser? CreatedByUser { get; set; }

        public ICollection<QuoteItem> Items { get; set; } = new List<QuoteItem>();

        [NotMapped]
        public bool IsExpired =>
            Status != QuoteStatus.Converted &&
            Status != QuoteStatus.Cancelled &&
            ValidUntil.Date < DateTime.Today;
    }

    public enum QuoteStatus
    {
        Draft = 0,
        Sent = 1,
        Accepted = 2,
        Converted = 3,
        Cancelled = 4
    }

    public class QuoteItem
    {
        public int Id { get; set; }

        [Required]
        public int QuoteId { get; set; }
        public Quote? Quote { get; set; }

        public int? ProductId { get; set; }
        public Product? Product { get; set; }

        [Required]
        [MaxLength(200)]
        public string Description { get; set; } = string.Empty;

        [Required]
        public decimal Quantity { get; set; } = 1;

        [Required]
        public decimal UnitPrice { get; set; } = 0;

        public decimal DiscountPercent { get; set; } = 0;

        [NotMapped]
        public decimal SubTotal => Math.Round(Quantity * UnitPrice * (1m - (DiscountPercent / 100m)), 2);
    }
}
