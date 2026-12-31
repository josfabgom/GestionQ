using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public enum StockTransferStatus
    {
        [Display(Name = "Borrador")]
        Draft = 0,
        [Display(Name = "En Tránsito")]
        InTransit = 1,
        [Display(Name = "Recibido")]
        Received = 2,
        [Display(Name = "Anulado")]
        Cancelled = 3
    }

    public class StockTransfer
    {
        public int Id { get; set; }

        [Required]
        [StringLength(30)]
        [Display(Name = "Nro. Remito")]
        public string TransferNumber { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Fecha")]
        public DateTime Date { get; set; } = DateTime.Now;

        [Required]
        [Display(Name = "Sucursal Origen")]
        public int OriginBranchId { get; set; }
        public Branch? OriginBranch { get; set; }

        [Required]
        [Display(Name = "Sucursal Destino")]
        public int DestinationBranchId { get; set; }
        public Branch? DestinationBranch { get; set; }

        [Display(Name = "Estado")]
        public StockTransferStatus Status { get; set; } = StockTransferStatus.Draft;

        public string? CreatedByUserId { get; set; }
        public IdentityUser? CreatedByUser { get; set; }

        public string? ReceivedByUserId { get; set; }
        public IdentityUser? ReceivedByUser { get; set; }

        [Display(Name = "Fecha Recepción")]
        public DateTime? ReceivedDate { get; set; }

        [StringLength(500)]
        [Display(Name = "Observaciones")]
        public string? Notes { get; set; }

        public ICollection<StockTransferItem> Items { get; set; } = new List<StockTransferItem>();
    }

    public class StockTransferItem
    {
        public int Id { get; set; }

        [Required]
        public int StockTransferId { get; set; }
        public StockTransfer? StockTransfer { get; set; }

        [Required]
        public int ProductId { get; set; }
        public Product? Product { get; set; }

        [Required]
        [Display(Name = "Cant. Enviada")]
        public decimal SentQuantity { get; set; }

        [Display(Name = "Cant. Recibida")]
        public decimal? ReceivedQuantity { get; set; }
    }
}
