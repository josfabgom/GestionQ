using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;

namespace GestionQ.Infrastructure.Services
{
    public interface IInvoicePdfParserService
    {
        Task<ParsedInvoicePdfResult> ParseAsync(Stream pdfStream, string? ownCompanyCuit = null);
    }

    public class ParsedInvoicePdfResult
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }

        public bool QrDetected { get; set; }
        public bool TextDetected { get; set; }
        public bool AppearsScannedImage { get; set; }
        public int PageCount { get; set; }

        // Datos del emisor (Proveedor)
        public string? SupplierCuit { get; set; }
        public string? SupplierNameGuess { get; set; }

        // Comprobante
        public PurchaseDocumentType? DocumentType { get; set; }
        public string? VoucherLetter { get; set; }
        public string? PointOfSale { get; set; }
        public string? VoucherNumber { get; set; }
        public DateTime? InvoiceDate { get; set; }
        public DateTime? DueDate { get; set; }
        public string? Cae { get; set; }

        // Totales e impuestos
        public bool CostsIncludeVat { get; set; }
        public decimal? NetAmount { get; set; }
        public decimal? ExemptAmount { get; set; }
        public decimal? DiscountAmount { get; set; }
        public decimal? VatAmount { get; set; }
        public decimal? PerceptionsAmount { get; set; }
        public decimal? InternalTaxesAmount { get; set; }
        public decimal? TotalAmount { get; set; }

        public List<ParsedInvoiceLineItem> Items { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    public class ParsedInvoiceLineItem
    {
        public string? SupplierSku { get; set; }
        public string Description { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal VatRate { get; set; } = 21m;
        public decimal LineSubtotal { get; set; }
    }
}
