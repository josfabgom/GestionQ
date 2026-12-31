using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public class ArcaAutoInvoiceResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string CAE { get; set; } = string.Empty;
        public string CAEExpiration { get; set; } = string.Empty;
        public string IssueDate { get; set; } = string.Empty;
        public string VoucherNumber { get; set; } = string.Empty;
        public string InvoiceType { get; set; } = string.Empty;
        public int InvoiceTypeCode { get; set; }
        public string CustomerTaxCondition { get; set; } = "Consumidor Final";
        public int CondicionIVAReceptorId { get; set; } = 5;
        public int DocTypeCode { get; set; } = 99;
        public string DocNumber { get; set; } = string.Empty;
        public decimal NetAmount { get; set; }
        public decimal VatAmount { get; set; }
        public decimal ExemptAmount { get; set; }
        public List<ElectronicInvoiceVatDetail> VatDetails { get; set; } = new();
        public string AssociatedVoucher { get; set; } = string.Empty;
        public string QrUrl { get; set; } = string.Empty;
        public int? InvoiceId { get; set; }
    }

    public interface IArcaAutomationService
    {
        Task<ArcaAutoInvoiceResult> EnsureInvoiceForSaleAsync(int saleId);
        Task<(bool Success, string Message)> EmitCreditNoteForCancelledSaleAsync(int saleId);
        Task<ArcaAutoInvoiceResult> EmitCreditNoteDetailedForCancelledSaleAsync(int saleId);
        void QueueAutoEmailIfEnabled(int invoiceId, string? customerEmail);
    }

    public class ArcaAutomationService : IArcaAutomationService
    {
        private readonly ApplicationDbContext _context;
        private readonly IElectronicInvoicingService _invoicingService;
        private readonly IConfiguration _config;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ArcaAutomationService> _logger;

        public ArcaAutomationService(
            ApplicationDbContext context,
            IElectronicInvoicingService invoicingService,
            IConfiguration config,
            IServiceScopeFactory scopeFactory,
            ILogger<ArcaAutomationService> logger)
        {
            _context = context;
            _invoicingService = invoicingService;
            _config = config;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public static string GetInvoiceTypeDesc(int code)
        {
            return code switch
            {
                1 => "Factura A",
                3 => "Nota de Crédito A",
                6 => "Factura B",
                8 => "Nota de Crédito B",
                11 => "Factura C",
                13 => "Nota de Crédito C",
                _ => "Comprobante"
            };
        }

        public static bool IsApprovedStatus(string? status)
        {
            return string.Equals(status, "Approved", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "Aprobado", StringComparison.OrdinalIgnoreCase);
        }

        private static (decimal NetAmount, decimal VatAmount, decimal ExemptAmount, decimal TargetTotal, List<ElectronicInvoiceVatDetail> VatDetails) BuildSaleVatBreakdown(Sale sale)
        {
            var grossByAfipRate = new Dictionary<(int AfipId, decimal Rate), decimal>();
            decimal exemptGross = 0m;

            static (int AfipId, decimal Rate) MapAfipVatRate(decimal ratePercent)
            {
                if (ratePercent <= 0m) return (3, 0m);
                (int id, decimal r)[] known = new[]
                {
                    (5, 21.0m),
                    (4, 10.5m),
                    (6, 27.0m),
                    (8, 5.0m),
                    (9, 2.5m)
                };
                return known.OrderBy(k => Math.Abs(k.r - ratePercent)).First();
            }

            foreach (var item in sale.Items)
            {
                decimal itemTotal = (item.Quantity * item.UnitPrice) - item.DiscountAmount;
                if (itemTotal < 0) itemTotal = 0;
                decimal vatRatePercent = item.Product?.VatRate?.Rate ?? 21.0m;

                if (vatRatePercent <= 0m)
                {
                    exemptGross += itemTotal;
                }
                else
                {
                    var key = MapAfipVatRate(vatRatePercent);
                    if (!grossByAfipRate.ContainsKey(key)) grossByAfipRate[key] = 0m;
                    grossByAfipRate[key] += itemTotal;
                }
            }

            decimal rawTotal = exemptGross + grossByAfipRate.Values.Sum();
            decimal targetTotal = Math.Round(sale.TotalAmount, 2);
            decimal scale = (rawTotal > 0m && Math.Abs(Math.Round(rawTotal, 2) - targetTotal) > 0.00m)
                ? (targetTotal / rawTotal)
                : 1m;

            var vatDetails = new List<ElectronicInvoiceVatDetail>();
            decimal exemptAmount = Math.Round(exemptGross * scale, 2);

            foreach (var kv in grossByAfipRate)
            {
                decimal scaledGross = Math.Round(kv.Value * scale, 2);
                if (scaledGross <= 0m) continue;
                decimal baseImp = Math.Round(scaledGross / (1m + (kv.Key.Rate / 100m)), 2);
                decimal vatImp = Math.Round(scaledGross - baseImp, 2);
                vatDetails.Add(new ElectronicInvoiceVatDetail
                {
                    AfipId = kv.Key.AfipId,
                    Rate = kv.Key.Rate,
                    BaseImp = baseImp,
                    Importe = vatImp
                });
            }

            decimal netAmount = Math.Round(vatDetails.Sum(v => v.BaseImp), 2);
            decimal vatAmount = Math.Round(vatDetails.Sum(v => v.Importe), 2);

            decimal sumCheck = Math.Round(netAmount + vatAmount + exemptAmount, 2);
            decimal diff = Math.Round(targetTotal - sumCheck, 2);
            if (diff != 0m)
            {
                if (vatDetails.Count > 0)
                {
                    var largest = vatDetails.OrderByDescending(v => v.BaseImp).First();
                    decimal adjustedGross = Math.Round(largest.BaseImp + largest.Importe + diff, 2);
                    largest.BaseImp = Math.Round(adjustedGross / (1m + (largest.Rate / 100m)), 2);
                    largest.Importe = Math.Round(adjustedGross - largest.BaseImp, 2);
                    netAmount = Math.Round(vatDetails.Sum(v => v.BaseImp), 2);
                    vatAmount = Math.Round(vatDetails.Sum(v => v.Importe), 2);
                }
                else
                {
                    exemptAmount = Math.Round(exemptAmount + diff, 2);
                }
            }
            targetTotal = Math.Round(netAmount + vatAmount + exemptAmount, 2);

            return (netAmount, vatAmount, exemptAmount, targetTotal, vatDetails);
        }

        private static bool IsTransientArcaError(string errors)
        {
            if (string.IsNullOrWhiteSpace(errors)) return true;
            return errors.Contains("ORA-01034", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("ORA-27101", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("ServiceUnavailable", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("BadGateway", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("GatewayTimeout", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("Error de conexión", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("Error interno de comunicación", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("alreadyAuthenticated", StringComparison.OrdinalIgnoreCase)
                || errors.Contains("ya posee un TA", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<ArcaAutoInvoiceResult> EnsureInvoiceForSaleAsync(int saleId)
        {
            var sale = await _context.Sales
                .Include(s => s.ElectronicInvoice)
                .Include(s => s.Customer)
                    .ThenInclude(c => c!.TaxCondition)
                .Include(s => s.PointOfSale)
                .Include(s => s.Items)
                    .ThenInclude(si => si.Product)
                        .ThenInclude(p => p!.VatRate)
                .FirstOrDefaultAsync(s => s.Id == saleId);

            if (sale == null)
            {
                return new ArcaAutoInvoiceResult { Success = false, Message = "La venta especificada no existe." };
            }

            var breakdown = BuildSaleVatBreakdown(sale);

            if (sale.ElectronicInvoice != null && IsApprovedStatus(sale.ElectronicInvoice.Status))
            {
                var existingType = string.IsNullOrWhiteSpace(sale.ElectronicInvoice.InvoiceTypeDesc)
                    ? GetInvoiceTypeDesc(sale.ElectronicInvoice.InvoiceTypeCode)
                    : sale.ElectronicInvoice.InvoiceTypeDesc;
                var qrUrl = await _invoicingService.BuildQrUrlAsync(sale.ElectronicInvoice);

                return new ArcaAutoInvoiceResult
                {
                    Success = true,
                    Message = "Esta venta ya posee una factura electrónica autorizada.",
                    CAE = sale.ElectronicInvoice.CAE,
                    CAEExpiration = sale.ElectronicInvoice.CAEExpirationDate.ToString("dd/MM/yyyy"),
                    IssueDate = sale.ElectronicInvoice.IssueDate.ToString("dd/MM/yyyy HH:mm"),
                    VoucherNumber = sale.ElectronicInvoice.FormattedVoucherNumber,
                    InvoiceType = existingType,
                    InvoiceTypeCode = sale.ElectronicInvoice.InvoiceTypeCode,
                    CustomerTaxCondition = string.IsNullOrWhiteSpace(sale.ElectronicInvoice.CustomerTaxCondition) ? "Consumidor Final" : sale.ElectronicInvoice.CustomerTaxCondition,
                    CondicionIVAReceptorId = sale.ElectronicInvoice.CondicionIVAReceptorId > 0 ? sale.ElectronicInvoice.CondicionIVAReceptorId : 5,
                    DocTypeCode = sale.ElectronicInvoice.DocTypeCode,
                    DocNumber = sale.ElectronicInvoice.DocNumber ?? string.Empty,
                    NetAmount = sale.ElectronicInvoice.NetAmount,
                    VatAmount = sale.ElectronicInvoice.VatAmount,
                    ExemptAmount = sale.ElectronicInvoice.ExemptAmount,
                    VatDetails = breakdown.VatDetails,
                    QrUrl = qrUrl,
                    InvoiceId = sale.ElectronicInvoice.Id
                };
            }

            decimal netAmount = breakdown.NetAmount;
            decimal vatAmount = breakdown.VatAmount;
            decimal exemptAmount = breakdown.ExemptAmount;
            decimal targetTotal = breakdown.TargetTotal;
            var vatDetails = breakdown.VatDetails;

            int defaultInvoiceTypeCode = 6; // Factura B
            int defaultCondicionIvaReceptor = 5; // Consumidor Final
            string customerCuit = new string((sale.Customer?.Cuit ?? string.Empty).Where(char.IsDigit).ToArray());
            string customerDni = new string((sale.Customer?.Dni ?? string.Empty).Where(char.IsDigit).ToArray());

            // Compatibilidad retroactiva: si un cliente creado previamente en POS guardó un CUIT de 11 dígitos en Dni
            if (string.IsNullOrWhiteSpace(customerCuit) && customerDni.Length == 11)
            {
                customerCuit = customerDni;
                customerDni = string.Empty;
            }

            int docTypeCode = 99;
            if (customerCuit.Length == 11)
            {
                docTypeCode = 80; // CUIT
            }
            else if (customerDni.Length >= 7 && customerDni.Length <= 8)
            {
                docTypeCode = 96; // DNI
            }
            else if (!string.IsNullOrWhiteSpace(customerCuit))
            {
                docTypeCode = 80;
            }
            else if (!string.IsNullOrWhiteSpace(customerDni))
            {
                docTypeCode = 96;
            }

            var companyTaxCondition = _config["CompanyInfo:TaxCondition"]?.ToLower() ?? "";
            bool isMonotributista = companyTaxCondition.Contains("monotributo") || companyTaxCondition.Contains("monotributista");

            if (isMonotributista)
            {
                defaultInvoiceTypeCode = 11; // Factura C
                defaultCondicionIvaReceptor = 5;
                if (sale.Customer?.TaxCondition != null)
                {
                    var taxConditionName = sale.Customer.TaxCondition.Name.ToLower();
                    if (taxConditionName.Contains("inscripto")) defaultCondicionIvaReceptor = 1;
                    else if (taxConditionName.Contains("monotributo") || taxConditionName.Contains("monotributista")) defaultCondicionIvaReceptor = 6;
                    else if (taxConditionName.Contains("exento")) defaultCondicionIvaReceptor = 4;
                }
            }
            else
            {
                if (sale.Customer?.TaxCondition != null)
                {
                    var taxConditionName = sale.Customer.TaxCondition.Name.ToLower();
                    if (taxConditionName.Contains("inscripto"))
                    {
                        defaultInvoiceTypeCode = 1; // Factura A
                        defaultCondicionIvaReceptor = 1; // Responsable Inscripto
                    }
                    else if (taxConditionName.Contains("monotributo") || taxConditionName.Contains("monotributista"))
                    {
                        // Ley 27.618 / RG 5003: Responsable Inscripto emite Factura A a Responsable Monotributo
                        defaultInvoiceTypeCode = 1; // Factura A
                        defaultCondicionIvaReceptor = 6; // Responsable Monotributo
                    }
                    else if (taxConditionName.Contains("exento"))
                    {
                        defaultInvoiceTypeCode = 6; // Factura B
                        defaultCondicionIvaReceptor = 4; // IVA Sujeto Exento
                    }
                }
            }

            var posId = sale.PointOfSaleId ?? 0;
            var posNumber = sale.PointOfSale?.PosNumber ?? 1;

            if (posId == 0)
            {
                var defaultPos = await _context.PointsOfSale.FirstOrDefaultAsync();
                if (defaultPos != null)
                {
                    posId = defaultPos.Id;
                    posNumber = defaultPos.PosNumber;
                }
            }

            var request = new ElectronicInvoiceRequest
            {
                PointOfSaleId = posId,
                PointOfSaleNumber = posNumber,
                InvoiceTypeCode = defaultInvoiceTypeCode,
                ConceptCode = 1,
                DocTypeCode = docTypeCode,
                DocNumber = docTypeCode == 80 ? customerCuit : (docTypeCode == 96 ? customerDni : string.Empty),
                CustomerName = sale.Customer?.Name ?? "Consumidor Final",
                CustomerTaxCondition = sale.Customer?.TaxCondition?.Name ?? "Consumidor Final",
                NetAmount = netAmount,
                VatAmount = vatAmount,
                ExemptAmount = exemptAmount,
                TotalAmount = targetTotal,
                VatDetails = vatDetails,
                CanMisMonExt = false,
                CondicionIVAReceptorId = defaultCondicionIvaReceptor
            };

            if (defaultInvoiceTypeCode == 1 && (docTypeCode != 80 || customerCuit.Length != 11))
            {
                string cuitErr = "Para emitir Factura A es obligatorio que el cliente tenga un CUIT válido de 11 dígitos.";
                await PersistFailedInvoiceAsync(sale, request, "Rejected", cuitErr);
                return new ArcaAutoInvoiceResult { Success = false, Message = cuitErr };
            }

            var serviceResponse = await _invoicingService.RequestCAEAsync(request);

            if (serviceResponse.Success)
            {
                var invoice = sale.ElectronicInvoice ?? new ElectronicInvoice { SaleId = sale.Id };
                invoice.PointOfSaleId = request.PointOfSaleId;
                invoice.PointOfSaleNumber = request.PointOfSaleNumber;
                invoice.InvoiceTypeCode = request.InvoiceTypeCode;
                invoice.InvoiceTypeDesc = GetInvoiceTypeDesc(request.InvoiceTypeCode);
                invoice.InvoiceNumber = serviceResponse.InvoiceNumber;
                invoice.IssueDate = DateTime.Now;
                invoice.ConceptCode = request.ConceptCode;
                invoice.DocTypeCode = request.DocTypeCode;
                invoice.DocNumber = request.DocNumber;
                invoice.CustomerName = request.CustomerName;
                invoice.CustomerTaxCondition = request.CustomerTaxCondition;
                invoice.NetAmount = request.NetAmount;
                invoice.VatAmount = request.VatAmount;
                invoice.ExemptAmount = request.ExemptAmount;
                invoice.TotalAmount = request.TotalAmount;
                invoice.CAE = serviceResponse.CAE;
                invoice.CAEExpirationDate = serviceResponse.CAEExpirationDate;
                invoice.Status = "Approved";
                invoice.ErrorMessage = null;
                invoice.CanMisMonExt = false;
                invoice.CondicionIVAReceptorId = request.CondicionIVAReceptorId;

                if (sale.ElectronicInvoice == null)
                {
                    _context.ElectronicInvoices.Add(invoice);
                    sale.ElectronicInvoice = invoice;
                }

                var hasPrintJob = await _context.FiscalPrintJobs.AnyAsync(j => j.SaleId == sale.Id);
                if (!hasPrintJob)
                {
                    _context.FiscalPrintJobs.Add(new FiscalPrintJob
                    {
                        SaleId = sale.Id,
                        CreatedDate = DateTime.Now,
                        Status = "Pending",
                        PrinterName = "Impresora Fiscal Térmica"
                    });
                }

                await _context.SaveChangesAsync();

                QueueAutoEmailIfEnabled(invoice.Id, sale.Customer?.Email);

                var qrUrl = await _invoicingService.BuildQrUrlAsync(invoice);
                return new ArcaAutoInvoiceResult
                {
                    Success = true,
                    Message = $"Factura {invoice.InvoiceTypeDesc} N° {invoice.FormattedVoucherNumber} autorizada con éxito.",
                    CAE = invoice.CAE,
                    CAEExpiration = invoice.CAEExpirationDate.ToString("dd/MM/yyyy"),
                    IssueDate = invoice.IssueDate.ToString("dd/MM/yyyy HH:mm"),
                    VoucherNumber = invoice.FormattedVoucherNumber,
                    InvoiceType = invoice.InvoiceTypeDesc,
                    InvoiceTypeCode = invoice.InvoiceTypeCode,
                    CustomerTaxCondition = string.IsNullOrWhiteSpace(invoice.CustomerTaxCondition) ? "Consumidor Final" : invoice.CustomerTaxCondition,
                    CondicionIVAReceptorId = invoice.CondicionIVAReceptorId,
                    DocTypeCode = invoice.DocTypeCode,
                    DocNumber = invoice.DocNumber ?? string.Empty,
                    NetAmount = invoice.NetAmount,
                    VatAmount = invoice.VatAmount,
                    ExemptAmount = invoice.ExemptAmount,
                    VatDetails = vatDetails,
                    QrUrl = qrUrl,
                    InvoiceId = invoice.Id
                };
            }

            var errors = string.Join("; ", serviceResponse.Errors);
            if (IsTransientArcaError(errors))
            {
                await PersistFailedInvoiceAsync(sale, request, "PendingRetry", errors);
                return new ArcaAutoInvoiceResult
                {
                    Success = false,
                    Message = "No se puede conectar con ARCA. Sus servidores están experimentando problemas técnicos. Se reintentará automáticamente."
                };
            }

            await PersistFailedInvoiceAsync(sale, request, "Rejected", errors);
            return new ArcaAutoInvoiceResult
            {
                Success = false,
                Message = "ARCA rechazó el comprobante: " + errors
            };
        }

        private async Task PersistFailedInvoiceAsync(Sale sale, ElectronicInvoiceRequest request, string status, string errorMessage)
        {
            try
            {
                var invoice = sale.ElectronicInvoice ?? new ElectronicInvoice { SaleId = sale.Id };
                invoice.PointOfSaleId = request.PointOfSaleId;
                invoice.PointOfSaleNumber = request.PointOfSaleNumber;
                invoice.InvoiceTypeCode = request.InvoiceTypeCode;
                invoice.InvoiceTypeDesc = GetInvoiceTypeDesc(request.InvoiceTypeCode);
                invoice.InvoiceNumber = 0;
                invoice.IssueDate = DateTime.Now;
                invoice.ConceptCode = request.ConceptCode;
                invoice.DocTypeCode = request.DocTypeCode;
                invoice.DocNumber = request.DocNumber;
                invoice.CustomerName = request.CustomerName;
                invoice.CustomerTaxCondition = request.CustomerTaxCondition;
                invoice.NetAmount = request.NetAmount;
                invoice.VatAmount = request.VatAmount;
                invoice.ExemptAmount = request.ExemptAmount;
                invoice.TotalAmount = request.TotalAmount;
                invoice.CAE = string.Empty;
                invoice.CAEExpirationDate = DateTime.Now;
                invoice.Status = status;
                invoice.ErrorMessage = errorMessage;
                invoice.CanMisMonExt = request.CanMisMonExt;
                invoice.CondicionIVAReceptorId = request.CondicionIVAReceptorId;

                if (sale.ElectronicInvoice == null)
                {
                    _context.ElectronicInvoices.Add(invoice);
                    sale.ElectronicInvoice = invoice;
                }

                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo persistir el estado {Status} de la factura para venta #{SaleId}", status, sale.Id);
            }
        }

        public async Task<(bool Success, string Message)> EmitCreditNoteForCancelledSaleAsync(int saleId)
        {
            var res = await EmitCreditNoteDetailedForCancelledSaleAsync(saleId);
            return (res.Success, res.Message);
        }

        public async Task<ArcaAutoInvoiceResult> EmitCreditNoteDetailedForCancelledSaleAsync(int saleId)
        {
            var sale = await _context.Sales
                .Include(s => s.ElectronicInvoice)
                .Include(s => s.PointOfSale)
                .Include(s => s.Items)
                    .ThenInclude(si => si.Product)
                        .ThenInclude(p => p!.VatRate)
                .FirstOrDefaultAsync(s => s.Id == saleId);

            if (sale == null || sale.ElectronicInvoice == null || !IsApprovedStatus(sale.ElectronicInvoice.Status))
            {
                return new ArcaAutoInvoiceResult { Success = true, Message = "La venta no posee factura electrónica aprobada." };
            }

            var breakdown = BuildSaleVatBreakdown(sale);
            string origVoucher = sale.ElectronicInvoice.FormattedVoucherNumber;
            string ncMarker = $"Nota de Crédito para Venta #{sale.FormattedTicketNumber}";
            var existingNc = await _context.ElectronicInvoices
                .FirstOrDefaultAsync(e =>
                    (e.InvoiceTypeCode == 3 || e.InvoiceTypeCode == 8 || e.InvoiceTypeCode == 13)
                    && e.ErrorMessage == ncMarker
                    && (e.Status == "Approved" || e.Status == "Aprobado"));

            if (existingNc != null)
            {
                var existingQr = await _invoicingService.BuildQrUrlAsync(existingNc);
                return new ArcaAutoInvoiceResult
                {
                    Success = true,
                    Message = $"Nota de Crédito {existingNc.FormattedVoucherNumber} ya fue emitida previamente.",
                    CAE = existingNc.CAE,
                    CAEExpiration = existingNc.CAEExpirationDate.ToString("dd/MM/yyyy"),
                    IssueDate = existingNc.IssueDate.ToString("dd/MM/yyyy HH:mm"),
                    VoucherNumber = existingNc.FormattedVoucherNumber,
                    InvoiceType = string.IsNullOrWhiteSpace(existingNc.InvoiceTypeDesc) ? GetInvoiceTypeDesc(existingNc.InvoiceTypeCode) : existingNc.InvoiceTypeDesc,
                    InvoiceTypeCode = existingNc.InvoiceTypeCode,
                    CustomerTaxCondition = string.IsNullOrWhiteSpace(existingNc.CustomerTaxCondition) ? "Consumidor Final" : existingNc.CustomerTaxCondition,
                    CondicionIVAReceptorId = existingNc.CondicionIVAReceptorId > 0 ? existingNc.CondicionIVAReceptorId : 5,
                    DocTypeCode = existingNc.DocTypeCode,
                    DocNumber = existingNc.DocNumber ?? string.Empty,
                    NetAmount = existingNc.NetAmount,
                    VatAmount = existingNc.VatAmount,
                    ExemptAmount = existingNc.ExemptAmount,
                    VatDetails = breakdown.VatDetails,
                    AssociatedVoucher = origVoucher,
                    QrUrl = existingQr,
                    InvoiceId = existingNc.Id
                };
            }

            int ncDocTypeCode = sale.ElectronicInvoice.InvoiceTypeCode switch
            {
                1 => 3,  // Factura A -> Nota de Crédito A
                6 => 8,  // Factura B -> Nota de Crédito B
                11 => 13, // Factura C -> Nota de Crédito C
                _ => 0
            };

            if (ncDocTypeCode == 0)
            {
                return new ArcaAutoInvoiceResult { Success = false, Message = "Tipo de comprobante original no soporta Nota de Crédito automática." };
            }

            int posId = sale.PointOfSaleId ?? sale.ElectronicInvoice.PointOfSaleId;
            int posNumber = sale.ElectronicInvoice.PointOfSaleNumber > 0
                ? sale.ElectronicInvoice.PointOfSaleNumber
                : (sale.PointOfSale?.PosNumber ?? 1);

            var invoiceRequest = new ElectronicInvoiceRequest
            {
                PointOfSaleId = posId,
                PointOfSaleNumber = posNumber,
                InvoiceTypeCode = ncDocTypeCode,
                ConceptCode = sale.ElectronicInvoice.ConceptCode > 0 ? sale.ElectronicInvoice.ConceptCode : 1,
                DocTypeCode = sale.ElectronicInvoice.DocTypeCode,
                DocNumber = sale.ElectronicInvoice.DocNumber ?? "0",
                CustomerName = sale.ElectronicInvoice.CustomerName,
                CustomerTaxCondition = sale.ElectronicInvoice.CustomerTaxCondition,
                TotalAmount = sale.ElectronicInvoice.TotalAmount,
                NetAmount = sale.ElectronicInvoice.NetAmount,
                VatAmount = sale.ElectronicInvoice.VatAmount,
                ExemptAmount = sale.ElectronicInvoice.ExemptAmount,
                VatDetails = breakdown.VatDetails,
                CondicionIVAReceptorId = sale.ElectronicInvoice.CondicionIVAReceptorId > 0 ? sale.ElectronicInvoice.CondicionIVAReceptorId : 5,
                CanMisMonExt = sale.ElectronicInvoice.CanMisMonExt,
                AssociatedVouchers = new List<ElectronicInvoiceAssociatedVoucher>
                {
                    new ElectronicInvoiceAssociatedVoucher
                    {
                        TypeCode = sale.ElectronicInvoice.InvoiceTypeCode,
                        PointOfSaleNumber = sale.ElectronicInvoice.PointOfSaleNumber,
                        Number = sale.ElectronicInvoice.InvoiceNumber,
                        Date = sale.ElectronicInvoice.IssueDate.ToString("yyyyMMdd")
                    }
                }
            };

            try
            {
                var afipResponse = await _invoicingService.RequestCAEAsync(invoiceRequest);
                var ncInvoice = new ElectronicInvoice
                {
                    SaleId = null, // Evitar colisión con índice único 1-a-1 de la factura original
                    PointOfSaleId = posId,
                    PointOfSaleNumber = posNumber,
                    InvoiceTypeCode = ncDocTypeCode,
                    InvoiceTypeDesc = GetInvoiceTypeDesc(ncDocTypeCode),
                    InvoiceNumber = afipResponse.Success ? afipResponse.InvoiceNumber : 0,
                    ConceptCode = invoiceRequest.ConceptCode,
                    DocTypeCode = invoiceRequest.DocTypeCode,
                    DocNumber = invoiceRequest.DocNumber,
                    CustomerName = sale.ElectronicInvoice.CustomerName,
                    CustomerTaxCondition = sale.ElectronicInvoice.CustomerTaxCondition,
                    TotalAmount = invoiceRequest.TotalAmount,
                    NetAmount = invoiceRequest.NetAmount,
                    VatAmount = invoiceRequest.VatAmount,
                    ExemptAmount = invoiceRequest.ExemptAmount,
                    IssueDate = DateTime.Now,
                    Status = afipResponse.Success ? "Approved" : "Rejected",
                    CAE = afipResponse.Success ? afipResponse.CAE : string.Empty,
                    CAEExpirationDate = afipResponse.Success ? afipResponse.CAEExpirationDate : DateTime.Now,
                    ErrorMessage = afipResponse.Success
                        ? ncMarker
                        : string.Join("; ", afipResponse.Errors),
                    CondicionIVAReceptorId = invoiceRequest.CondicionIVAReceptorId
                };

                _context.ElectronicInvoices.Add(ncInvoice);
                await _context.SaveChangesAsync();

                if (afipResponse.Success)
                {
                    var qrUrl = await _invoicingService.BuildQrUrlAsync(ncInvoice);
                    return new ArcaAutoInvoiceResult
                    {
                        Success = true,
                        Message = $"Nota de Crédito {ncInvoice.FormattedVoucherNumber} emitida correctamente.",
                        CAE = ncInvoice.CAE,
                        CAEExpiration = ncInvoice.CAEExpirationDate.ToString("dd/MM/yyyy"),
                        IssueDate = ncInvoice.IssueDate.ToString("dd/MM/yyyy HH:mm"),
                        VoucherNumber = ncInvoice.FormattedVoucherNumber,
                        InvoiceType = ncInvoice.InvoiceTypeDesc,
                        InvoiceTypeCode = ncInvoice.InvoiceTypeCode,
                        CustomerTaxCondition = string.IsNullOrWhiteSpace(ncInvoice.CustomerTaxCondition) ? "Consumidor Final" : ncInvoice.CustomerTaxCondition,
                        CondicionIVAReceptorId = ncInvoice.CondicionIVAReceptorId,
                        DocTypeCode = ncInvoice.DocTypeCode,
                        DocNumber = ncInvoice.DocNumber ?? string.Empty,
                        NetAmount = ncInvoice.NetAmount,
                        VatAmount = ncInvoice.VatAmount,
                        ExemptAmount = ncInvoice.ExemptAmount,
                        VatDetails = breakdown.VatDetails,
                        AssociatedVoucher = origVoucher,
                        QrUrl = qrUrl,
                        InvoiceId = ncInvoice.Id
                    };
                }

                return new ArcaAutoInvoiceResult
                {
                    Success = false,
                    Message = ncInvoice.ErrorMessage ?? "Error al emitir Nota de Crédito en ARCA."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al emitir Nota de Crédito automática para venta {SaleId}", saleId);
                return new ArcaAutoInvoiceResult { Success = false, Message = ex.Message };
            }
        }

        public void QueueAutoEmailIfEnabled(int invoiceId, string? customerEmail)
        {
            if (string.IsNullOrWhiteSpace(customerEmail)) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var autoSendSetting = await db.SystemSettings.AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Key == "Afip_AutoSendEmail");

                    if (!string.Equals(autoSendSetting?.Value, "true", StringComparison.OrdinalIgnoreCase))
                        return;

                    var emailService = scope.ServiceProvider.GetService<IEmailService>();
                    var pdfGenerator = scope.ServiceProvider.GetService<IInvoicePdfGenerator>();
                    var cfg = scope.ServiceProvider.GetRequiredService<IConfiguration>();

                    if (emailService == null || pdfGenerator == null) return;

                    var invoice = await db.ElectronicInvoices
                        .Include(e => e.PointOfSale)
                            .ThenInclude(p => p!.Branch)
                        .Include(e => e.Sale)
                            .ThenInclude(s => s!.Branch)
                        .Include(e => e.Sale)
                            .ThenInclude(s => s!.Items)
                                .ThenInclude(si => si.Product)
                        .FirstOrDefaultAsync(e => e.Id == invoiceId);

                    if (invoice == null || !IsApprovedStatus(invoice.Status)) return;

                    string companyName = cfg["CompanyInfo:Name"] ?? "GestionQ";
                    string companyCuit = (await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "Afip_Cuit"))?.Value
                        ?? cfg["CompanyInfo:Cuit"] ?? "";
                    string companyCondition = cfg["CompanyInfo:TaxCondition"] ?? "";
                    string companyAddress = cfg["CompanyInfo:Address"] ?? "";

                    byte[] pdfBytes = pdfGenerator.GeneratePdf(invoice, companyName, companyCuit, companyCondition, companyAddress);
                    string subject = $"Factura {invoice.InvoiceTypeDesc} N° {invoice.FormattedVoucherNumber} de {companyName}";
                    string htmlMessage = $"<h3>Hola,</h3><p>Adjunto a este correo encontrarás tu comprobante electrónico (<strong>{invoice.InvoiceTypeDesc} N° {invoice.FormattedVoucherNumber}</strong>).</p><p>CAE: <strong>{invoice.CAE}</strong> (Vto: {invoice.CAEExpirationDate:dd/MM/yyyy})</p><p>Gracias por tu compra.</p>";
                    string fileName = $"Factura_{invoice.FormattedVoucherNumber}.pdf";

                    await emailService.SendEmailAsync(customerEmail.Trim(), subject, htmlMessage, fileName, pdfBytes);
                    _logger.LogInformation("Factura {Voucher} enviada automáticamente a {Email}", invoice.FormattedVoucherNumber, customerEmail);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "No se pudo enviar automáticamente la factura {InvoiceId} a {Email}", invoiceId, customerEmail);
                }
            });
        }
    }
}
