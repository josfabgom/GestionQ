using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using GestionQ.Infrastructure.Services;

using Microsoft.AspNetCore.Identity;

namespace GestionQ.Web.Controllers
{
    [Authorize]
    public class SalesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IConfiguration _config;
        private readonly IMercadoPagoService _mpService;
        private readonly IElectronicInvoicingService _electronicInvoicingService;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;
        private readonly IAuditService _auditService;

        public SalesController(
            ApplicationDbContext context, 
            UserManager<IdentityUser> userManager, 
            IConfiguration config,
            IMercadoPagoService mpService,
            IElectronicInvoicingService electronicInvoicingService,
            IBranchContextService branchContext,
            IStockService stockService,
            IAuditService auditService)
        {
            _context = context;
            _userManager = userManager;
            _config = config;
            _mpService = mpService;
            _electronicInvoicingService = electronicInvoicingService;
            _branchContext = branchContext;
            _stockService = stockService;
            _auditService = auditService;
        }

        public async Task<IActionResult> Index(DateTime? startDate, DateTime? endDate, string? customerName, string? ticketNumber, string? statusFilter, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            if (!startDate.HasValue && !endDate.HasValue && string.IsNullOrEmpty(customerName) && string.IsNullOrEmpty(ticketNumber) && string.IsNullOrEmpty(statusFilter))
            {
                // Default to today's sales
                startDate = DateTime.Today;
                endDate = DateTime.Today;
            }

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();

            var query = _context.Sales
                .AsNoTracking()
                .Include(s => s.Customer)
                .Include(s => s.PointOfSale)
                .Include(s => s.Branch)
                .Include(s => s.ElectronicInvoice)
                .AsQueryable();

            if (currentBranchId.HasValue)
            {
                query = query.Where(s => s.BranchId == currentBranchId.Value);
            }

            if (startDate.HasValue)
            {
                query = query.Where(s => s.Date >= startDate.Value.Date);
            }
            if (endDate.HasValue)
            {
                var end = endDate.Value.Date.AddDays(1);
                query = query.Where(s => s.Date < end);
            }
            if (!string.IsNullOrWhiteSpace(customerName))
            {
                query = query.Where(s => s.Customer != null && s.Customer.Name.Contains(customerName.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(ticketNumber))
            {
                var ticketClean = ticketNumber.Trim();
                if (ticketClean.Contains("-") || ticketClean.Contains("."))
                {
                    var sep = ticketClean.Contains("-") ? '-' : '.';
                    var parts = ticketClean.Split(sep);
                    if (parts.Length == 2 && int.TryParse(parts[0], out int posNumber) && int.TryParse(parts[1], out int saleId))
                    {
                        query = query.Where(s =>
                            (s.PointOfSale != null && s.PointOfSale.PosNumber == posNumber && (s.PosTicketNumber == saleId || s.Id == saleId)) ||
                            (s.ElectronicInvoice != null && s.ElectronicInvoice.PointOfSaleNumber == posNumber && s.ElectronicInvoice.InvoiceNumber == saleId));
                    }
                }
                else if (int.TryParse(ticketClean, out int exactId))
                {
                    query = query.Where(s =>
                        s.PosTicketNumber == exactId ||
                        s.Id.ToString().Contains(exactId.ToString()) ||
                        (s.ElectronicInvoice != null && s.ElectronicInvoice.InvoiceNumber == exactId));
                }
                else
                {
                    query = query.Where(s =>
                        s.Id.ToString().Contains(ticketClean) ||
                        (s.ElectronicInvoice != null && s.ElectronicInvoice.CAE.Contains(ticketClean)));
                }
            }

            if (statusFilter == "arca")
            {
                query = query.Where(s => s.ElectronicInvoice != null && (s.ElectronicInvoice.Status == "Approved" || s.ElectronicInvoice.Status == "Aprobado"));
            }
            else if (statusFilter == "pending_arca")
            {
                query = query.Where(s => s.RequestElectronicInvoice && !s.IsCancelled && (s.ElectronicInvoice == null || (s.ElectronicInvoice.Status != "Approved" && s.ElectronicInvoice.Status != "Aprobado")));
            }
            else if (statusFilter == "cancelled")
            {
                query = query.Where(s => s.IsCancelled);
            }

            int totalItems = await query.CountAsync();
            decimal filteredNetTotal = await query.Where(s => !s.IsCancelled).SumAsync(s => (decimal?)s.TotalAmount) ?? 0m;
            int filteredArcaCount = await query.CountAsync(s => s.ElectronicInvoice != null && (s.ElectronicInvoice.Status == "Approved" || s.ElectronicInvoice.Status == "Aprobado"));
            int filteredCancelledCount = await query.CountAsync(s => s.IsCancelled);

            var sales = await query
                .OrderByDescending(s => s.Date)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.StartDate = startDate?.ToString("yyyy-MM-dd");
            ViewBag.EndDate = endDate?.ToString("yyyy-MM-dd");
            ViewBag.CustomerName = customerName;
            ViewBag.TicketNumber = ticketNumber;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.FilteredNetTotal = filteredNetTotal;
            ViewBag.FilteredArcaCount = filteredArcaCount;
            ViewBag.FilteredCancelledCount = filteredCancelledCount;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };

            return View(sales);
        }

        public IActionResult Create()
        {
            TempData["Message"] = "Las ventas de mostrador se realizan exclusivamente desde la aplicación Caja POS.";
            return RedirectToAction(nameof(Index));
        }

        [NonAction]
        public async Task<IActionResult> CreateLegacy()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound();

            var terminalPosId = Request.Cookies["TerminalPOSId"];
            if (string.IsNullOrEmpty(terminalPosId))
            {
                TempData["Message"] = "Esta PC no ha sido configurada como Punto de Venta. Por favor, identifícala primero.";
                return RedirectToAction("Index", "POSConfig");
            }

            var openRegister = await _context.CashRegisters
                .FirstOrDefaultAsync(c => c.UserId == user.Id && c.ClosingDate == null);

            if (openRegister == null)
            {
                TempData["Message"] = "No tienes una caja abierta. Por favor, realiza la apertura de tu turno para poder vender.";
                return RedirectToAction("Open", "CashRegisters");
            }

            ViewBag.Customers = await _context.Customers.Where(c => c.IsActive).ToListAsync();
            ViewBag.Products = await _context.Products.Where(p => (p.Stock > 0 || p.IsDepartment) && p.IsActive).ToListAsync();
            ViewBag.PaymentMethods = await _context.PaymentMethods.Where(p => p.IsActive).ToListAsync();
            ViewBag.Departments = await _context.Departments.Include(d => d.VatRate).Include(d => d.VirtualProduct).ToListAsync();
            ViewBag.Promotions = await _context.PromotionRules
                .Where(r => r.IsActive && r.StartDate <= DateTime.Now && r.EndDate >= DateTime.Now)
                .Include(r => r.Products)
                .ToListAsync();
            return View();
        }

        public async Task<IActionResult> Details(int id)
        {
            var sale = await _context.Sales
                .Include(s => s.Customer)
                .Include(s => s.PointOfSale)
                .Include(s => s.ElectronicInvoice)
                .Include(s => s.Items)
                .ThenInclude(i => i.Product)
                .Include(s => s.Payments)
                .ThenInclude(p => p.PaymentMethod)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (sale == null) return NotFound();
            return View(sale);
        }

        [HttpPost]
        public async Task<IActionResult> CreateSale([FromBody] SaleRequest model)
        {
            if (model == null || model.Items == null || !model.Items.Any())
                return BadRequest("No items in sale or invalid request.");

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var user = await _userManager.GetUserAsync(User);
                if (user == null) return BadRequest("Usuario no válido.");

                var openRegister = await _context.CashRegisters
                    .FirstOrDefaultAsync(c => c.UserId == user.Id && c.ClosingDate == null);

                if (openRegister == null) return BadRequest("No existe una caja abierta para operar.");

                // Validar que la terminal actual coincida con la caja abierta
                var terminalPosId = Request.Cookies["TerminalPOSId"];
                if (string.IsNullOrEmpty(terminalPosId) || int.Parse(terminalPosId) != openRegister.PointOfSaleId)
                {
                    var currentPos = await _context.PointsOfSale.FindAsync(string.IsNullOrEmpty(terminalPosId) ? 0 : int.Parse(terminalPosId));
                    var openedPos = await _context.PointsOfSale.FindAsync(openRegister.PointOfSaleId);
                    
                    return BadRequest($"Conflicto de Terminal: Estás intentando vender desde '{currentPos?.Name ?? "Desconocida"}', pero tu caja abierta pertenece a '{openedPos?.Name ?? "Otra Terminal"}'. Por favor, vuelve a la PC original o cierra tu caja actual para abrir una nueva aquí.");
                }

                int saleBranchId = openRegister.BranchId
                    ?? (await _context.PointsOfSale.Where(p => p.Id == openRegister.PointOfSaleId).Select(p => p.BranchId).FirstOrDefaultAsync())
                    ?? await _branchContext.GetEffectiveWriteBranchIdAsync();

                decimal subtotalBruto = 0;
                decimal totalPromoDiscounts = 0;
                var saleItems = new List<SaleItem>();

                foreach (var item in model.Items)
                {
                    var product = await _context.Products.FindAsync(item.ProductId);
                    if (product == null) return BadRequest("Producto no encontrado");

                    var bp = !product.IsDepartment
                        ? await _stockService.GetOrCreateBranchProductAsync(saleBranchId, product.Id)
                        : null;

                    decimal price = bp != null ? bp.Price : product.Price;
                    string? customName = null;

                    if (product.IsDepartment)
                    {
                        price = item.UnitPrice ?? product.Price;
                        customName = item.CustomName?.ToUpper();
                    }
                    else
                    {
                        decimal availableStock = bp?.Stock ?? product.Stock;
                        if (availableStock < item.Quantity)
                            return BadRequest($"Stock insuficiente en la sucursal para {product.Name}");
                    }

                    var itemBruto = price * item.Quantity;
                    subtotalBruto += itemBruto;
                    totalPromoDiscounts += item.DiscountAmount;

                    saleItems.Add(new SaleItem
                    {
                        ProductId = product.Id,
                        Quantity = item.Quantity,
                        UnitPrice = price,
                        DiscountAmount = item.DiscountAmount,
                        CustomName = customName
                    });

                    if (!product.IsDepartment)
                    {
                        await _stockService.AdjustStockAsync(
                            saleBranchId,
                            product.Id,
                            -item.Quantity,
                            MovementType.Sale,
                            $"Venta de {item.Quantity} un.",
                            saveChanges: false);
                    }
                }

                // Calcular descuento general (cliente o manual)
                decimal generalDiscount = 0;
                if (model.DiscountPercentage > 0)
                {
                    generalDiscount = (subtotalBruto - totalPromoDiscounts) * (model.DiscountPercentage / 100);
                }
                else if (model.DiscountAmount > totalPromoDiscounts)
                {
                    generalDiscount = model.DiscountAmount - totalPromoDiscounts;
                }

                decimal totalDiscount = totalPromoDiscounts + generalDiscount;
                decimal netTotal = Math.Max(0, subtotalBruto - totalDiscount);
                decimal paymentDiscount = model.PaymentDiscountAmount;
                decimal finalTotal = Math.Max(0, netTotal - paymentDiscount);

                var sale = new Sale
                {
                    Date = DateTime.Now,
                    CustomerId = model.CustomerId > 0 ? model.CustomerId : null,
                    SubTotal = subtotalBruto,
                    DiscountAmount = totalDiscount,
                    PaymentDiscountAmount = paymentDiscount,
                    TotalAmount = finalTotal,
                    UserId = user.Id,
                    CashRegisterId = openRegister.Id,
                    PointOfSaleId = openRegister.PointOfSaleId,
                    BranchId = saleBranchId,
                    RequestElectronicInvoice = model.RequestElectronicInvoice,
                    Items = saleItems,
                    Payments = model.Payments?.Select(p => new SalePayment
                    {
                        PaymentMethodId = p.PaymentMethodId,
                        Amount = p.Amount,
                        TransactionReference = p.TransactionReference
                    }).ToList() ?? new List<SalePayment>()
                };

                if (sale.CustomerId.HasValue)
                {
                    var customer = await _context.Customers.FindAsync(sale.CustomerId.Value);
                    if (customer != null)
                    {
                        if (!customer.IsActive)
                            return BadRequest("El cliente seleccionado no está activo para operar.");

                        // Decrease balance indicating they owe us more (cuenta corriente)
                        decimal totalPaid = sale.Payments.Sum(p => p.Amount);
                        decimal difference = sale.TotalAmount - totalPaid;
                        customer.Balance -= difference;
                        _context.Customers.Update(customer);
                    }
                }
                _context.Sales.Add(sale);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                if (sale.RequestElectronicInvoice)
                {
                    try {
                        await GenerateElectronicInvoiceForSale(sale.Id);
                    } catch (Exception ex) {
                        // Log or handle error, but sale is already committed
                        Console.WriteLine($"Error AFIP: {ex.Message}");
                    }
                }

                return Ok(sale.Id);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                return BadRequest($"Error: {ex.Message}");
            }
        }

        public async Task<IActionResult> PrintTicket(int id)
        {
            var sale = await _context.Sales
                .Include(s => s.Customer)
                .Include(s => s.PointOfSale)
                .Include(s => s.Items)
                .ThenInclude(i => i.Product)
                .Include(s => s.Payments)
                .ThenInclude(p => p.PaymentMethod)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (sale == null) return NotFound();

            // Buscar nombres de promociones aplicadas a la venta
            var productIds = sale.Items.Select(i => i.ProductId).ToList();
            var promotions = await _context.PromotionRules
                .Where(r => r.StartDate <= sale.Date && r.EndDate >= sale.Date)
                .Include(r => r.Products)
                .ToListAsync();

            var promoNames = new Dictionary<int, string>();
            foreach (var item in sale.Items.Where(i => i.DiscountAmount > 0))
            {
                var matchingPromo = promotions.FirstOrDefault(r => r.Products.Any(p => p.ProductId == item.ProductId));
                if (matchingPromo != null)
                {
                    promoNames[item.ProductId] = matchingPromo.Name;
                }
                else
                {
                    promoNames[item.ProductId] = "Descuento Promoción";
                }
            }
            ViewBag.PromoNames = promoNames;

            ViewBag.CompanyName = _config["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyAddress = _config["CompanyInfo:Address"] ?? "";
            ViewBag.CompanyPhone = _config["CompanyInfo:Phone"] ?? "";
            ViewBag.CompanyEmail = _config["CompanyInfo:Email"] ?? "";

            return View(sale);
        }

        [HttpPost]
        public async Task<IActionResult> CancelSale(int id)
        {
            var sale = await _context.Sales
                .Include(s => s.Payments)
                .ThenInclude(p => p.PaymentMethod)
                .Include(s => s.Items)
                .ThenInclude(i => i.Product)
                .Include(s => s.ElectronicInvoice)
                .Include(s => s.PointOfSale)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (sale == null)
            {
                return Json(new { success = false, message = "Venta no encontrada." });
            }

            if (sale.IsCancelled)
            {
                return Json(new { success = false, message = "La venta ya se encuentra anulada." });
            }

            // MP Refund
            var mpPayment = sale.Payments.FirstOrDefault(p => p.PaymentMethod != null && p.PaymentMethod.Name.Contains("Mercado Pago") && !string.IsNullOrEmpty(p.TransactionReference));
            if (mpPayment != null)
            {
                var config = await _context.MercadoPagoConfigs
                    .Where(c => c.IsActive && (c.PointOfSaleId == null || c.PointOfSaleId == sale.PointOfSaleId))
                    .FirstOrDefaultAsync();

                string accessToken = config?.AccessToken;

                if (string.IsNullOrEmpty(accessToken))
                {
                    return Json(new { success = false, message = "No hay configuración de Mercado Pago para este Punto de Venta configurada en el Panel." });
                }

                var refundResult = await _mpService.RefundPaymentAsync(mpPayment.TransactionReference, accessToken);
                if (!refundResult.Success)
                {
                    return Json(new { success = false, message = "No se pudo devolver el dinero en Mercado Pago: " + refundResult.ErrorMessage });
                }
            }

            // Anular Venta
            sale.IsCancelled = true;
            sale.CancellationDate = DateTime.Now;

            // Devolver Stock en la sucursal de la venta
            int cancelBranchId = sale.BranchId
                ?? sale.PointOfSale?.BranchId
                ?? await _branchContext.GetEffectiveWriteBranchIdAsync();

            foreach (var item in sale.Items)
            {
                if (item.Product != null && !item.Product.IsDepartment)
                {
                    await _stockService.AdjustStockAsync(
                        cancelBranchId,
                        item.ProductId,
                        item.Quantity,
                        MovementType.Return,
                        $"Anulación Venta #{sale.FormattedTicketNumber}",
                        saleId: sale.Id,
                        saveChanges: false);
                }
            }

            // Nota de Crédito AFIP si corresponde
            if (sale.ElectronicInvoice != null && (sale.ElectronicInvoice.Status == "Approved" || sale.ElectronicInvoice.Status == "Aprobado"))
            {
                // La Nota de Crédito tiene un comprobante distinto según la factura original
                int ncDocTypeCode = 0;
                switch (sale.ElectronicInvoice.InvoiceTypeCode)
                {
                    case 1: ncDocTypeCode = 3; break; // Factura A -> Nota de Crédito A
                    case 6: ncDocTypeCode = 8; break; // Factura B -> Nota de Crédito B
                    case 11: ncDocTypeCode = 13; break; // Factura C -> Nota de Crédito C
                }

                if (ncDocTypeCode != 0 && sale.PointOfSale != null)
                {
                    var invoiceRequest = new ElectronicInvoiceRequest
                    {
                        PointOfSaleId = sale.PointOfSaleId.Value,
                        PointOfSaleNumber = sale.PointOfSale.PosNumber,
                        InvoiceTypeCode = ncDocTypeCode,
                        ConceptCode = sale.ElectronicInvoice.ConceptCode,
                        DocTypeCode = sale.ElectronicInvoice.DocTypeCode,
                        DocNumber = sale.ElectronicInvoice.DocNumber ?? "0",
                        CustomerName = sale.ElectronicInvoice.CustomerName,
                        CustomerTaxCondition = sale.ElectronicInvoice.CustomerTaxCondition,
                        TotalAmount = sale.ElectronicInvoice.TotalAmount,
                        NetAmount = sale.ElectronicInvoice.NetAmount,
                        VatAmount = sale.ElectronicInvoice.VatAmount,
                        ExemptAmount = sale.ElectronicInvoice.ExemptAmount,
                        CondicionIVAReceptorId = sale.ElectronicInvoice.CondicionIVAReceptorId,
                        CanMisMonExt = sale.ElectronicInvoice.CanMisMonExt
                    };

                    try
                    {
                        var afipResponse = await _electronicInvoicingService.RequestCAEAsync(invoiceRequest);
                        
                        // Guardar la nueva NC en la BD
                        var ncInvoice = new ElectronicInvoice
                        {
                            SaleId = null, // Set to null to avoid unique constraint violation on SaleId (original invoice already has it)
                            PointOfSaleId = sale.PointOfSaleId.Value,
                            PointOfSaleNumber = invoiceRequest.PointOfSaleNumber,
                            InvoiceTypeCode = invoiceRequest.InvoiceTypeCode,
                            InvoiceTypeDesc = ncDocTypeCode == 3 ? "Nota de Crédito A" : ncDocTypeCode == 8 ? "Nota de Crédito B" : "Nota de Crédito C",
                            InvoiceNumber = afipResponse.Success ? afipResponse.InvoiceNumber : 0,
                            ConceptCode = invoiceRequest.ConceptCode,
                            DocTypeCode = invoiceRequest.DocTypeCode,
                            DocNumber = invoiceRequest.DocNumber.ToString(),
                            CustomerName = sale.ElectronicInvoice.CustomerName,
                            CustomerTaxCondition = sale.ElectronicInvoice.CustomerTaxCondition,
                            TotalAmount = invoiceRequest.TotalAmount,
                            NetAmount = invoiceRequest.NetAmount,
                            VatAmount = invoiceRequest.VatAmount,
                            ExemptAmount = invoiceRequest.ExemptAmount,
                            IssueDate = DateTime.Now,
                            Status = afipResponse.Success ? "Aprobado" : "Rechazado",
                            CAE = afipResponse.Success ? afipResponse.CAE : null,
                            CAEExpirationDate = afipResponse.Success ? afipResponse.CAEExpirationDate : DateTime.MinValue,
                            ErrorMessage = afipResponse.Success 
                                ? $"Nota de Crédito para Venta #{sale.FormattedTicketNumber}" 
                                : (string.Join(", ", afipResponse.Errors).Contains("ORA-01034") || string.Join(", ", afipResponse.Errors).Contains("ORA-27101") || string.Join(", ", afipResponse.Errors).Contains("ServiceUnavailable") || string.Join(", ", afipResponse.Errors).Contains("BadGateway") || string.Join(", ", afipResponse.Errors).Contains("GatewayTimeout")
                                    ? "No se puede conectar con ARCA (Problema técnico en sus servidores)."
                                    : string.Join(", ", afipResponse.Errors)),
                            CondicionIVAReceptorId = sale.ElectronicInvoice.CondicionIVAReceptorId
                        };
                        _context.ElectronicInvoices.Add(ncInvoice);
                    }
                    catch (Exception ex)
                    {
                        // Si falla AFIP igual guardamos la anulación interna pero devolvemos mensaje de error parcial
                        await _context.SaveChangesAsync();
                        return Json(new { success = true, message = "Venta anulada y dinero devuelto, pero error al emitir la Nota de Crédito en AFIP: " + ex.Message });
                    }
                }
            }

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Ventas",
                "AnularVenta",
                $"Anulación Venta #{sale.FormattedTicketNumber} por ${sale.TotalAmount:N2}",
                entityName: "Sale",
                entityId: sale.Id.ToString(),
                severity: "Warning",
                branchId: sale.BranchId);

            return Json(new { success = true, message = "Venta anulada y devuelta correctamente." });
        }

        private async Task GenerateElectronicInvoiceForSale(int saleId)
        {
            var sale = await _context.Sales
                .Include(s => s.Customer).ThenInclude(c => c.TaxCondition)
                .Include(s => s.PointOfSale)
                .Include(s => s.Items).ThenInclude(si => si.Product).ThenInclude(p => p.VatRate)
                .FirstOrDefaultAsync(s => s.Id == saleId);

            if (sale == null || (sale.ElectronicInvoice != null && sale.ElectronicInvoice.Status == "Approved")) return;

            decimal netAmount = 0, vatAmount = 0, exemptAmount = 0;
            foreach (var item in sale.Items)
            {
                decimal itemTotal = item.Quantity * item.UnitPrice;
                decimal vatRatePercent = item.Product?.VatRate?.Rate ?? 21.0m;
                if (vatRatePercent == 0) exemptAmount += itemTotal;
                else { decimal net = itemTotal / (1 + (vatRatePercent / 100)); vatAmount += (itemTotal - net); netAmount += net; }
            }

            int defaultInvoiceTypeCode = 6, defaultCondicionIvaReceptor = 5, docTypeCode = 99;
            string customerCuit = sale.Customer?.Cuit ?? "", customerDni = sale.Customer?.Dni ?? "";
            if (!string.IsNullOrWhiteSpace(customerCuit)) docTypeCode = 80; else if (!string.IsNullOrWhiteSpace(customerDni)) docTypeCode = 96;

            var companyTaxCondition = _config["CompanyInfo:TaxCondition"]?.ToLower() ?? "";
            bool isMonotributista = companyTaxCondition.Contains("monotributo") || companyTaxCondition.Contains("monotributista");

            if (isMonotributista) {
                defaultInvoiceTypeCode = 11;
                if (sale.Customer?.TaxCondition != null) {
                    var tName = sale.Customer.TaxCondition.Name.ToLower();
                    if (tName.Contains("inscripto")) defaultCondicionIvaReceptor = 1;
                    else if (tName.Contains("monotributo")) defaultCondicionIvaReceptor = 6;
                    else if (tName.Contains("exento")) defaultCondicionIvaReceptor = 4;
                }
            } else {
                if (sale.Customer?.TaxCondition != null) {
                    var tName = sale.Customer.TaxCondition.Name.ToLower();
                    if (tName.Contains("inscripto")) { defaultInvoiceTypeCode = 1; defaultCondicionIvaReceptor = 1; }
                    else if (tName.Contains("monotributo")) { defaultInvoiceTypeCode = 6; defaultCondicionIvaReceptor = 6; }
                    else if (tName.Contains("exento")) { defaultInvoiceTypeCode = 6; defaultCondicionIvaReceptor = 4; }
                }
            }

            var posId = sale.PointOfSaleId ?? 0;
            var posNumber = sale.PointOfSale?.PosNumber ?? 1;
            if (posId == 0) { var defaultPos = await _context.PointsOfSale.FirstOrDefaultAsync(); if (defaultPos != null) { posId = defaultPos.Id; posNumber = defaultPos.PosNumber; } }

            var request = new GestionQ.Infrastructure.Services.ElectronicInvoiceRequest {
                PointOfSaleId = posId, PointOfSaleNumber = posNumber, InvoiceTypeCode = defaultInvoiceTypeCode, ConceptCode = 1, DocTypeCode = docTypeCode,
                DocNumber = !string.IsNullOrWhiteSpace(customerCuit) ? customerCuit : (!string.IsNullOrWhiteSpace(customerDni) ? customerDni : "0"),
                CustomerName = sale.Customer?.Name ?? "Consumidor Final", CustomerTaxCondition = sale.Customer?.TaxCondition?.Name ?? "Consumidor Final",
                NetAmount = netAmount, VatAmount = vatAmount, ExemptAmount = exemptAmount, TotalAmount = sale.TotalAmount, CondicionIVAReceptorId = defaultCondicionIvaReceptor
            };

            var response = await _electronicInvoicingService.RequestCAEAsync(request);
                var errors = string.Join(" | ", response.Errors);
                if (errors.Contains("ORA-01034") || errors.Contains("ORA-27101") || errors.Contains("ServiceUnavailable") || errors.Contains("BadGateway") || errors.Contains("GatewayTimeout"))
                {
                    errors = "No se puede conectar con ARCA (Problema técnico en sus servidores).";
                }

                var ei = new ElectronicInvoice {
                    SaleId = sale.Id, PointOfSaleId = posId, PointOfSaleNumber = posNumber, InvoiceTypeCode = defaultInvoiceTypeCode, InvoiceNumber = response.InvoiceNumber,
                    IssueDate = DateTime.Now, TotalAmount = sale.TotalAmount, NetAmount = netAmount, VatAmount = vatAmount, ExemptAmount = exemptAmount,
                    Status = response.Status, CAE = response.CAE, CAEExpirationDate = response.CAEExpirationDate != default ? response.CAEExpirationDate : DateTime.Now,
                    ErrorMessage = errors
                };
            _context.ElectronicInvoices.Add(ei);
            await _context.SaveChangesAsync();
        }
    }

    public class SaleRequest
    {
        public int? CustomerId { get; set; }
        public List<SaleRequestItem> Items { get; set; } = new();
        public List<SaleRequestPayment>? Payments { get; set; }
        public decimal DiscountPercentage { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal PaymentDiscountAmount { get; set; }
        public bool RequestElectronicInvoice { get; set; }
    }

    public class SaleRequestItem
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal? UnitPrice { get; set; }
        public string? CustomName { get; set; }
    }

    public class SaleRequestPayment
    {
        public int PaymentMethodId { get; set; }
        public decimal Amount { get; set; }
        public string? TransactionReference { get; set; }
    }
}
