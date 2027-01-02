using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Sales.View)]
    public class QuotesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;
        private readonly IArcaAutomationService _arcaAutomation;
        private readonly IEmailService _emailService;
        private readonly IAuditService _auditService;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IConfiguration _config;

        public QuotesController(
            ApplicationDbContext context,
            IBranchContextService branchContext,
            IStockService stockService,
            IArcaAutomationService arcaAutomation,
            IEmailService emailService,
            IAuditService auditService,
            UserManager<IdentityUser> userManager,
            IConfiguration config)
        {
            _context = context;
            _branchContext = branchContext;
            _stockService = stockService;
            _arcaAutomation = arcaAutomation;
            _emailService = emailService;
            _auditService = auditService;
            _userManager = userManager;
            _config = config;
        }

        private async Task<string> GenerateNextQuoteNumberAsync()
        {
            var last = await _context.Quotes
                .AsNoTracking()
                .OrderByDescending(q => q.Id)
                .Select(q => new { q.Id, q.QuoteNumber })
                .FirstOrDefaultAsync();

            int next = (last?.Id ?? 0) + 1;
            if (last != null && last.QuoteNumber.StartsWith("PRES-") && int.TryParse(last.QuoteNumber.Substring(5), out int parsed) && parsed >= next)
                next = parsed + 1;

            return $"PRES-{next:D6}";
        }

        public async Task<IActionResult> Index(string? q, string? status)
        {
            var branchId = await _branchContext.GetCurrentBranchIdAsync();
            var query = _context.Quotes
                .AsNoTracking()
                .Include(x => x.Customer)
                .Include(x => x.Branch)
                .Include(x => x.Items)
                .AsQueryable();

            if (branchId.HasValue)
                query = query.Where(x => x.BranchId == branchId.Value);

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();
                query = query.Where(x => x.QuoteNumber.Contains(term) || x.CustomerName.Contains(term));
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (status.Equals("Expired", StringComparison.OrdinalIgnoreCase))
                    query = query.Where(x => x.Status != QuoteStatus.Converted && x.Status != QuoteStatus.Cancelled && x.ValidUntil < DateTime.Today);
                else if (Enum.TryParse<QuoteStatus>(status, true, out var st))
                    query = query.Where(x => x.Status == st);
            }

            var quotes = await query
                .OrderByDescending(x => x.Date)
                .ThenByDescending(x => x.Id)
                .ToListAsync();

            ViewBag.SearchQuery = q ?? "";
            ViewBag.StatusFilter = status ?? "";
            return View(quotes);
        }

        [Authorize(Policy = Permissions.Sales.Create)]
        public async Task<IActionResult> Create(int? customerId)
        {
            ViewBag.Customers = await _context.Customers.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();
            ViewBag.Branches = await _branchContext.GetAccessibleBranchesAsync();
            ViewBag.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.PreselectedCustomerId = customerId;
            return View();
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Sales.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            int? customerId,
            string? customerName,
            string? customerEmail,
            string? customerPhone,
            string? customerCuit,
            int branchId,
            int validDays,
            decimal discountPercent,
            string? notes,
            string itemsJson)
        {
            var dtoItems = JsonSerializer.Deserialize<List<QuoteItemInput>>(
                string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            dtoItems = dtoItems.Where(i => i.Quantity > 0 && !string.IsNullOrWhiteSpace(i.Description)).ToList();
            if (!dtoItems.Any())
            {
                TempData["Error"] = "Debe agregar al menos un ítem al presupuesto.";
                return RedirectToAction(nameof(Create), new { customerId });
            }

            Customer? cust = null;
            if (customerId.HasValue && customerId.Value > 0)
            {
                cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId.Value);
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = branchId > 0 ? branchId : await _branchContext.GetEffectiveWriteBranchIdAsync();
            validDays = validDays > 0 ? validDays : 15;

            var quote = new Quote
            {
                QuoteNumber = await GenerateNextQuoteNumberAsync(),
                Date = DateTime.Now,
                ValidUntil = DateTime.Today.AddDays(validDays),
                CustomerId = cust?.Id,
                CustomerName = !string.IsNullOrWhiteSpace(customerName) ? customerName.Trim() : (cust?.Name ?? "Consumidor Final"),
                CustomerEmail = !string.IsNullOrWhiteSpace(customerEmail) ? customerEmail.Trim() : cust?.Email,
                CustomerPhone = !string.IsNullOrWhiteSpace(customerPhone) ? customerPhone.Trim() : cust?.Phone,
                CustomerCuit = !string.IsNullOrWhiteSpace(customerCuit) ? customerCuit.Trim() : cust?.Cuit,
                BranchId = targetBranchId,
                DiscountPercent = Math.Clamp(discountPercent, 0m, 100m),
                Notes = notes?.Trim(),
                Status = QuoteStatus.Draft,
                CreatedByUserId = user?.Id
            };

            decimal subTotal = 0m;
            foreach (var dto in dtoItems)
            {
                var qi = new QuoteItem
                {
                    ProductId = dto.ProductId > 0 ? dto.ProductId : null,
                    Description = dto.Description.Trim(),
                    Quantity = dto.Quantity,
                    UnitPrice = Math.Round(dto.UnitPrice, 2),
                    DiscountPercent = Math.Clamp(dto.DiscountPercent, 0m, 100m)
                };
                subTotal += qi.SubTotal;
                quote.Items.Add(qi);
            }

            quote.SubTotal = Math.Round(subTotal, 2);
            quote.DiscountAmount = Math.Round(quote.SubTotal * (quote.DiscountPercent / 100m), 2);
            quote.TotalAmount = Math.Max(0m, Math.Round(quote.SubTotal - quote.DiscountAmount, 2));

            _context.Quotes.Add(quote);
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Presupuesto {quote.QuoteNumber} creado por ${quote.TotalAmount:N2}.";
            return RedirectToAction(nameof(Details), new { id = quote.Id });
        }

        public async Task<IActionResult> Details(int id)
        {
            var quote = await _context.Quotes
                .AsNoTracking()
                .Include(q => q.Customer)
                .Include(q => q.Branch)
                .Include(q => q.CreatedByUser)
                .Include(q => q.ConvertedSale)
                .Include(q => q.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(q => q.Id == id);

            if (quote == null) return NotFound();

            ViewBag.PaymentMethods = await _context.PaymentMethods.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync();
            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            return View(quote);
        }

        public async Task<IActionResult> Print(int id)
        {
            var quote = await _context.Quotes
                .AsNoTracking()
                .Include(q => q.Customer)
                .Include(q => q.Branch)
                .Include(q => q.Items)
                .FirstOrDefaultAsync(q => q.Id == id);

            if (quote == null) return NotFound();

            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyCuit = _config["CompanyInfo:Cuit"] ?? "";
            ViewBag.CompanyAddress = _config["CompanyInfo:Address"] ?? "";
            ViewBag.CompanyPhone = _config["CompanyInfo:Phone"] ?? "";
            return View(quote);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Sales.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendEmail(int id, string? targetEmail)
        {
            var quote = await _context.Quotes
                .Include(q => q.Items)
                .FirstOrDefaultAsync(q => q.Id == id);
            if (quote == null) return NotFound();

            string email = !string.IsNullOrWhiteSpace(targetEmail) ? targetEmail.Trim() : (quote.CustomerEmail ?? "");
            if (string.IsNullOrWhiteSpace(email))
            {
                TempData["Error"] = "El presupuesto no tiene email de cliente configurado.";
                return RedirectToAction(nameof(Details), new { id });
            }

            try
            {
                string company = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
                string rowsHtml = string.Join("", quote.Items.Select(i =>
                    $"<tr><td style='padding:6px;border-bottom:1px solid #ddd;'>{i.Description}</td>" +
                    $"<td style='padding:6px;border-bottom:1px solid #ddd;text-align:right;'>{i.Quantity:0.##}</td>" +
                    $"<td style='padding:6px;border-bottom:1px solid #ddd;text-align:right;'>${i.UnitPrice:N2}</td>" +
                    $"<td style='padding:6px;border-bottom:1px solid #ddd;text-align:right;'>${i.SubTotal:N2}</td></tr>"));

                string html = $"<h2>Presupuesto {quote.QuoteNumber} - {company}</h2>" +
                              $"<p>Estimado/a {quote.CustomerName}, le enviamos nuestra cotización (válida hasta el <strong>{quote.ValidUntil:dd/MM/yyyy}</strong>):</p>" +
                              $"<table style='width:100%;border-collapse:collapse;'><thead><tr><th style='text-align:left;'>Detalle</th><th style='text-align:right;'>Cant.</th><th style='text-align:right;'>Precio</th><th style='text-align:right;'>Subtotal</th></tr></thead><tbody>{rowsHtml}</tbody></table>" +
                              $"<p style='font-size:16px;'><strong>TOTAL: ${quote.TotalAmount:N2}</strong></p>" +
                              (!string.IsNullOrWhiteSpace(quote.Notes) ? $"<p>Observaciones: {quote.Notes}</p>" : "");

                await _emailService.SendEmailAsync(email, $"Presupuesto {quote.QuoteNumber} - {company}", html);
                if (quote.Status == QuoteStatus.Draft)
                {
                    quote.Status = QuoteStatus.Sent;
                    await _context.SaveChangesAsync();
                }

                TempData["Success"] = $"Presupuesto {quote.QuoteNumber} enviado por email a {email}.";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error al enviar email: " + ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Sales.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConvertToSale(int id, int paymentMethodId, bool requestArca, bool affectsCentralCash = true)
        {
            var quote = await _context.Quotes
                .Include(q => q.Items)
                .FirstOrDefaultAsync(q => q.Id == id);
            if (quote == null) return NotFound();

            if (quote.Status == QuoteStatus.Converted && quote.ConvertedSaleId.HasValue)
            {
                TempData["Message"] = "Este presupuesto ya fue convertido en venta.";
                return RedirectToAction("Details", "Sales", new { id = quote.ConvertedSaleId.Value });
            }

            var paymentMethod = await _context.PaymentMethods.FindAsync(paymentMethodId);
            if (paymentMethod == null)
            {
                TempData["Error"] = "Debe seleccionar un medio de pago válido.";
                return RedirectToAction(nameof(Details), new { id });
            }

            bool isCtaCte = paymentMethod.Name.Contains("Cuenta Corriente", StringComparison.OrdinalIgnoreCase) ||
                            paymentMethod.Name.Contains("Cta. Cte", StringComparison.OrdinalIgnoreCase);

            if (isCtaCte && !quote.CustomerId.HasValue)
            {
                TempData["Error"] = "Para vender en Cuenta Corriente el presupuesto debe estar asociado a un Cliente registrado.";
                return RedirectToAction(nameof(Details), new { id });
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = quote.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();

            var defaultPos = await _context.PointsOfSale
                .AsNoTracking()
                .Where(p => p.IsActive && (p.BranchId == targetBranchId || p.BranchId == null))
                .OrderByDescending(p => p.BranchId == targetBranchId)
                .FirstOrDefaultAsync();

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var sale = new Sale
                {
                    Date = DateTime.Now,
                    CustomerId = quote.CustomerId,
                    SubTotal = quote.SubTotal,
                    DiscountAmount = quote.DiscountAmount,
                    PaymentDiscountAmount = 0m,
                    TotalAmount = quote.TotalAmount,
                    UserId = user?.Id,
                    PointOfSaleId = defaultPos?.Id,
                    BranchId = targetBranchId,
                    RequestElectronicInvoice = requestArca,
                    IsSynced = true,
                    SyncedAt = DateTime.Now
                };

                // Si hay ítems sin producto vinculado, buscar un producto virtual / genérico si existe o solo asociar los que tienen ProductId
                var fallbackProd = await _context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.IsActive);

                foreach (var qi in quote.Items)
                {
                    int prodId = qi.ProductId ?? fallbackProd?.Id ?? 0;
                    if (prodId <= 0) continue;

                    decimal lineDisc = Math.Round(qi.Quantity * qi.UnitPrice * (qi.DiscountPercent / 100m), 2);
                    sale.Items.Add(new SaleItem
                    {
                        ProductId = prodId,
                        Quantity = qi.Quantity,
                        UnitPrice = qi.UnitPrice,
                        DiscountAmount = lineDisc,
                        CustomName = qi.ProductId.HasValue ? null : qi.Description
                    });
                }

                if (!isCtaCte)
                {
                    sale.Payments.Add(new SalePayment
                    {
                        PaymentMethodId = paymentMethod.Id,
                        Amount = quote.TotalAmount,
                        TransactionReference = $"Presupuesto {quote.QuoteNumber}"
                    });
                }

                _context.Sales.Add(sale);
                await _context.SaveChangesAsync();

                // Descontar stock de los productos reales del presupuesto
                foreach (var qi in quote.Items.Where(x => x.ProductId.HasValue))
                {
                    await _stockService.AdjustStockAsync(
                        targetBranchId,
                        qi.ProductId!.Value,
                        -qi.Quantity,
                        MovementType.Sale,
                        $"Venta #{sale.Id} (desde Presupuesto {quote.QuoteNumber})",
                        saleId: sale.Id,
                        saveChanges: false);
                }

                // Impactar Cuenta Corriente o Caja Central
                if (isCtaCte && quote.CustomerId.HasValue)
                {
                    var customer = await _context.Customers.FindAsync(quote.CustomerId.Value);
                    if (customer != null)
                    {
                        customer.Balance = Math.Round(customer.Balance - quote.TotalAmount, 2);
                    }
                }
                else if (affectsCentralCash)
                {
                    _context.CentralCashMovements.Add(new CentralCashMovement
                    {
                        Date = DateTime.Now,
                        Type = "Ingreso",
                        Amount = quote.TotalAmount,
                        Concept = $"Venta #{sale.Id} ({paymentMethod.Name}) desde Presupuesto {quote.QuoteNumber}",
                        UserId = user?.Id,
                        BranchId = targetBranchId
                    });
                }

                quote.Status = QuoteStatus.Converted;
                quote.ConvertedSaleId = sale.Id;

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                string arcaNote = "";
                if (requestArca)
                {
                    var arcaRes = await _arcaAutomation.EnsureInvoiceForSaleAsync(sale.Id);
                    arcaNote = arcaRes.Success
                        ? $" Factura ARCA aprobada (CAE {arcaRes.CAE})."
                        : $" Venta creada; ARCA quedó pendiente ({arcaRes.Message}).";
                }

                await _auditService.LogAsync(
                    "Ventas",
                    "ConvertirPresupuesto",
                    $"Presupuesto {quote.QuoteNumber} convertido en Venta #{sale.Id} por ${sale.TotalAmount:N2} ({paymentMethod.Name})",
                    entityName: "Quote",
                    entityId: quote.Id.ToString(),
                    severity: "Info",
                    branchId: targetBranchId);

                TempData["Success"] = $"Presupuesto {quote.QuoteNumber} convertido en Venta #{sale.Id}.{arcaNote}";
                return RedirectToAction("Details", "Sales", new { id = sale.Id });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "Error al convertir el presupuesto en venta: " + ex.Message;
                return RedirectToAction(nameof(Details), new { id });
            }
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Sales.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var quote = await _context.Quotes.FindAsync(id);
            if (quote == null) return NotFound();
            quote.Status = QuoteStatus.Cancelled;
            await _context.SaveChangesAsync();
            TempData["Success"] = $"Presupuesto {quote.QuoteNumber} anulado.";
            return RedirectToAction(nameof(Index));
        }
    }

    public class QuoteItemInput
    {
        public int ProductId { get; set; }
        public string Description { get; set; } = string.Empty;
        public decimal Quantity { get; set; } = 1;
        public decimal UnitPrice { get; set; }
        public decimal DiscountPercent { get; set; }
    }
}
