using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GestionQ.Infrastructure.Services
{
    public interface IElectronicInvoicingService
    {
        Task<ElectronicInvoiceResponse> RequestCAEAsync(ElectronicInvoiceRequest request);
        Task<int> GetLastAuthorizedVoucherAsync(int posNumber, int voucherTypeCode);
        Task<bool> CheckInfrastructureStatusAsync(); // FEDummy
        Task<ElectronicInvoiceDetails?> GetInvoiceDetailsAsync(int posNumber, int invoiceTypeCode, int invoiceNumber);
        Task<ArcaCertificateStatus> GetCertificateStatusAsync(bool forceRefresh = false);
        Task<string> BuildQrUrlAsync(GestionQ.Domain.Entities.ElectronicInvoice invoice);
        Task<ArcaTaxpayerInfo> LookupCuitAsync(string cuit);
    }

    public class ArcaTaxpayerInfo
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public string Cuit { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string Locality { get; set; } = string.Empty;
        public string TaxCondition { get; set; } = "Consumidor Final";
    }

    public class ArcaCertificateStatus
    {
        public bool IsConfigured { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public DateTime? ExpiresAt { get; set; }
        public int DaysRemaining { get; set; }
        public bool IsExpired { get; set; }
        public bool IsExpiringSoon { get; set; } // <= 30 días
        public string? ErrorMessage { get; set; }
    }

    public class ElectronicInvoiceRequest
    {
        public int PointOfSaleId { get; set; }
        public int PointOfSaleNumber { get; set; }
        public int InvoiceTypeCode { get; set; } // 1=Factura A, 6=Factura B, 11=Factura C
        public int ConceptCode { get; set; } // 1=Productos, 2=Servicios, 3=Ambos
        public int DocTypeCode { get; set; } // 80=CUIT, 96=DNI, 99=Consumidor Final Sin Identificar
        public string DocNumber { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerTaxCondition { get; set; } = string.Empty;
        
        public decimal NetAmount { get; set; }
        public decimal VatAmount { get; set; }
        public decimal ExemptAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public List<ElectronicInvoiceVatDetail> VatDetails { get; set; } = new();
        public List<ElectronicInvoiceAssociatedVoucher> AssociatedVouchers { get; set; } = new();
        
        // --- ARCA v4.0 Specifications (RG 4291 / RG 5616 - March 2025) ---
        public bool CanMisMonExt { get; set; } // Cancelled in same foreign currency
        public int CondicionIVAReceptorId { get; set; } // VAT receiver condition code (e.g. 1=Resp. Inscripto, 5=Consumidor Final, etc.)
    }

    public class ElectronicInvoiceAssociatedVoucher
    {
        public int TypeCode { get; set; } // 1=FA, 6=FB, 11=FC
        public int PointOfSaleNumber { get; set; }
        public int Number { get; set; }
        public string? Cuit { get; set; }
        public string? Date { get; set; } // yyyyMMdd
    }

    public class ElectronicInvoiceVatDetail
    {
        public int AfipId { get; set; } // 4=10.5%, 5=21%, 6=27%, 8=5%, 9=2.5%
        public decimal Rate { get; set; }
        public decimal BaseImp { get; set; }
        public decimal Importe { get; set; }
    }

    public class ElectronicInvoiceResponse
    {
        public bool Success { get; set; }
        public string CAE { get; set; } = string.Empty;
        public DateTime CAEExpirationDate { get; set; }
        public int InvoiceNumber { get; set; }
        public string Status { get; set; } = "Rejected"; // Approved, Rejected, Observed
        public List<string> Errors { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    public class ElectronicInvoiceDetails
    {
        public int InvoiceNumber { get; set; }
        public int InvoiceTypeCode { get; set; }
        public int PointOfSaleNumber { get; set; }
        public string CAE { get; set; } = string.Empty;
        public DateTime CAEExpirationDate { get; set; }
        public string Status { get; set; } = string.Empty;
        public string DocNumber { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public decimal NetAmount { get; set; }
        public decimal VatAmount { get; set; }
        public string Date { get; set; } = string.Empty; // CbteFch (yyyyMMdd)
    }
}
