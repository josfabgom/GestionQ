using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Purchases.View)]
    public class PurchasesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;
        private readonly ISupplierAccountService _accountService;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IInvoicePdfParserService _pdfParser;
        private readonly IConfiguration _configuration;
        private readonly IAuditService _auditService;

        public PurchasesController(
            ApplicationDbContext context,
            IWebHostEnvironment env,
            IBranchContextService branchContext,
            IStockService stockService,
            ISupplierAccountService accountService,
            UserManager<IdentityUser> userManager,
            IInvoicePdfParserService pdfParser,
            IConfiguration configuration,
            IAuditService auditService)
        {
            _context = context;
            _env = env;
            _branchContext = branchContext;
            _stockService = stockService;
            _accountService = accountService;
            _userManager = userManager;
            _pdfParser = pdfParser;
            _configuration = configuration;
            _auditService = auditService;
        }

        public async Task<IActionResult> Index(
            string? q,
            string? statusFilter,
            string? paymentFilter,
            int? supplierId,
            DateTime? fromDate,
            DateTime? toDate,
            int page = 1,
            int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            var query = _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .AsQueryable();

            if (currentBranchId.HasValue)
            {
                query = query.Where(p => p.BranchId == currentBranchId.Value);
            }

            if (supplierId.HasValue)
            {
                query = query.Where(p => p.SupplierId == supplierId.Value);
            }

            if (fromDate.HasValue)
            {
                var start = fromDate.Value.Date;
                query = query.Where(p => (p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date) >= start);
            }

            if (toDate.HasValue)
            {
                var end = toDate.Value.Date.AddDays(1);
                query = query.Where(p => (p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date) < end);
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(p =>
                    (p.ReferenceNumber != null && p.ReferenceNumber.Contains(term)) ||
                    (p.Notes != null && p.Notes.Contains(term)) ||
                    (p.Supplier != null && (p.Supplier.Name.Contains(term) || (p.Supplier.TaxId != null && p.Supplier.TaxId.Contains(term)))));
            }

            if (statusFilter == "pending")
                query = query.Where(p => p.Status == PurchaseStatus.Pending);
            else if (statusFilter == "received")
                query = query.Where(p => p.Status == PurchaseStatus.Received);
            else if (statusFilter == "cancelled")
                query = query.Where(p => p.Status == PurchaseStatus.Cancelled);
            else
                query = query.Where(p => p.Status != PurchaseStatus.Cancelled);

            var today = DateTime.Today;
            if (paymentFilter == "unpaid")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Received &&
                                         p.DocumentType != PurchaseDocumentType.CreditNote &&
                                         p.PaidAmount <= 0.005m && p.TotalAmount > 0);
            }
            else if (paymentFilter == "partial")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Received &&
                                         p.DocumentType != PurchaseDocumentType.CreditNote &&
                                         p.PaidAmount > 0.005m && p.PaidAmount < p.TotalAmount - 0.005m);
            }
            else if (paymentFilter == "paid")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Received &&
                                         (p.DocumentType == PurchaseDocumentType.CreditNote || p.PaidAmount >= p.TotalAmount - 0.005m));
            }
            else if (paymentFilter == "overdue")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Received &&
                                         p.DocumentType != PurchaseDocumentType.CreditNote &&
                                         p.DueDate != null && p.DueDate < today &&
                                         p.TotalAmount > p.PaidAmount + 0.005m);
            }

            // KPIs sobre el universo filtrado
            var kpiRows = await query
                .Select(p => new { p.Status, p.DocumentType, p.TotalAmount, p.PaidAmount, p.DueDate })
                .ToListAsync();

            decimal kpiTotal = kpiRows.Where(x => x.Status != PurchaseStatus.Cancelled)
                .Sum(x => x.DocumentType == PurchaseDocumentType.CreditNote ? -x.TotalAmount : x.TotalAmount);
            decimal kpiPendingPay = kpiRows
                .Where(x => x.Status == PurchaseStatus.Received && x.DocumentType != PurchaseDocumentType.CreditNote && x.TotalAmount > x.PaidAmount)
                .Sum(x => x.TotalAmount - x.PaidAmount);
            decimal kpiOverdue = kpiRows
                .Where(x => x.Status == PurchaseStatus.Received && x.DocumentType != PurchaseDocumentType.CreditNote && x.DueDate.HasValue && x.DueDate.Value.Date < today && x.TotalAmount > x.PaidAmount)
                .Sum(x => x.TotalAmount - x.PaidAmount);
            int kpiPendingReceive = kpiRows.Count(x => x.Status == PurchaseStatus.Pending);

            int totalItems = kpiRows.Count;
            var purchases = await query
                .OrderByDescending(p => p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date)
                .ThenByDescending(p => p.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.PaymentFilter = paymentFilter;
            ViewBag.SupplierId = supplierId;
            ViewBag.FromDate = fromDate;
            ViewBag.ToDate = toDate;
            ViewBag.Suppliers = await _context.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
            ViewBag.KpiTotal = kpiTotal;
            ViewBag.KpiPendingPay = kpiPendingPay;
            ViewBag.KpiOverdue = kpiOverdue;
            ViewBag.KpiPendingReceive = kpiPendingReceive;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(purchases);
        }

        [Authorize(Policy = Permissions.Purchases.Create)]
        public async Task<IActionResult> Create(int? supplierId, PurchaseDocumentType? documentType, int? relatedPurchaseId, int? purchaseOrderId = null)
        {
            Purchase? related = null;
            if (relatedPurchaseId.HasValue)
            {
                related = await _context.Purchases
                    .AsNoTracking()
                    .Include(p => p.Supplier)
                    .FirstOrDefaultAsync(p => p.Id == relatedPurchaseId.Value);
                if (related != null && !supplierId.HasValue)
                {
                    supplierId = related.SupplierId;
                }
            }

            PurchaseOrder? sourceOrder = null;
            string preloadedItemsJson = "[]";
            if (purchaseOrderId.HasValue)
            {
                sourceOrder = await _context.PurchaseOrders
                    .AsNoTracking()
                    .Include(po => po.Supplier)
                    .Include(po => po.Items)
                        .ThenInclude(i => i.Product)
                            .ThenInclude(p => p!.VatRate)
                    .FirstOrDefaultAsync(po => po.Id == purchaseOrderId.Value);
                if (sourceOrder != null)
                {
                    supplierId ??= sourceOrder.SupplierId;
                    preloadedItemsJson = System.Text.Json.JsonSerializer.Serialize(sourceOrder.Items.Select(i => new
                    {
                        productId = i.ProductId,
                        name = i.Product?.Name ?? i.Description ?? $"Producto #{i.ProductId}",
                        quantity = i.Quantity,
                        unitCost = i.EstimatedUnitCost,
                        previousBaseCost = i.EstimatedUnitCost,
                        discountPercent = 0m,
                        vatRate = i.Product?.VatRate?.Rate ?? 21m,
                        isPesable = i.Product?.IsPesable ?? false
                    }));
                }
            }

            ViewBag.Suppliers = await _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .Where(s => s.IsActive)
                .OrderBy(s => s.Name)
                .ToListAsync();
            ViewBag.Branches = await _branchContext.GetAccessibleBranchesAsync();
            ViewBag.DefaultBranchId = sourceOrder?.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.PaymentMethods = await _context.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.Name).ToListAsync();
            ViewBag.VatRates = await _context.VatRates.AsNoTracking().Where(v => v.IsActive).OrderByDescending(v => v.Rate).ToListAsync();
            ViewBag.PreselectedSupplierId = supplierId;
            ViewBag.PreselectedDocumentType = documentType ?? PurchaseDocumentType.Invoice;
            ViewBag.RelatedPurchase = related;
            ViewBag.SourcePurchaseOrder = sourceOrder;
            ViewBag.PreloadedItemsJson = preloadedItemsJson;

            return View();
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] PurchaseViewModel vm)
        {
            var dtoItems = System.Text.Json.JsonSerializer.Deserialize<List<PurchaseItemInputDto>>(
                string.IsNullOrWhiteSpace(vm.ItemsJson) ? "[]" : vm.ItemsJson,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            bool isExpense = string.Equals(vm.EntryMode, "expense", StringComparison.OrdinalIgnoreCase);
            bool isPending = string.Equals(vm.EntryMode, "pending", StringComparison.OrdinalIgnoreCase);
            bool isImmediate = !isExpense && !isPending;
            bool isCreditNote = vm.DocumentType == PurchaseDocumentType.CreditNote;

            if (!isExpense && !isCreditNote && !dtoItems.Any())
            {
                return Json(new { success = false, message = "Agregá al menos un producto o seleccioná el modo 'Gasto / Servicio sin stock'." });
            }

            // Construir ReferenceNumber normalizado
            string? referenceNumber = vm.ReferenceNumber?.Trim();
            string? posPart = vm.PointOfSale?.Trim();
            string? numPart = vm.VoucherNumber?.Trim();

            if (string.IsNullOrWhiteSpace(referenceNumber) && (!string.IsNullOrWhiteSpace(posPart) || !string.IsNullOrWhiteSpace(numPart)))
            {
                string pStr = (posPart ?? "0").PadLeft(5, '0');
                if (pStr.Length > 5) pStr = pStr.Substring(0, 5);
                string nStr = (numPart ?? "0").PadLeft(8, '0');
                if (nStr.Length > 8) nStr = nStr.Substring(0, 8);
                referenceNumber = $"{pStr}-{nStr}";
            }

            if (!string.IsNullOrWhiteSpace(referenceNumber))
            {
                bool exists = await _context.Purchases.AnyAsync(p =>
                    p.Status != PurchaseStatus.Cancelled &&
                    p.SupplierId == vm.SupplierId &&
                    p.DocumentType == vm.DocumentType &&
                    p.VoucherLetter == vm.VoucherLetter &&
                    p.ReferenceNumber == referenceNumber);

                if (exists)
                {
                    return Json(new { success = false, message = $"El comprobante {vm.VoucherLetter} {referenceNumber} ya existe para este proveedor." });
                }
            }
            else
            {
                var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "NextInternalSupplierNumber");
                int nextNum = 1;
                if (setting != null && int.TryParse(setting.Value, out var num))
                {
                    nextNum = num;
                }
                referenceNumber = "INT-" + nextNum.ToString("D8");
                if (setting == null)
                    _context.SystemSettings.Add(new SystemSetting { Key = "NextInternalSupplierNumber", Value = (nextNum + 1).ToString() });
                else
                    setting.Value = (nextNum + 1).ToString();
            }

            decimal totalAmount = Math.Round(vm.TotalAmount, 2);
            if (totalAmount <= 0)
            {
                decimal computed = Math.Round(
                    vm.NetAmount + vm.ExemptAmount - vm.DiscountAmount + vm.VatAmount + vm.PerceptionsAmount + vm.InternalTaxesAmount,
                    2);
                totalAmount = computed;
            }

            if (totalAmount <= 0)
            {
                return Json(new { success = false, message = "El importe total del comprobante debe ser mayor a $0." });
            }

            if (vm.PayNow && vm.PaymentCondition == PurchasePaymentCondition.Cash && !isCreditNote && !isPending && !vm.PaymentMethodId.HasValue)
            {
                return Json(new { success = false, message = "Seleccioná un medio de pago para registrar el pago al contado." });
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(vm.BranchId);
            var targetBranch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == targetBranchId);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                bool affectsStock = !isExpense && dtoItems.Any();
                var invoiceDate = vm.InvoiceDate.Year > 2000 ? vm.InvoiceDate.Date : DateTime.Today;

                var purchase = new Purchase
                {
                    SupplierId = vm.SupplierId,
                    BranchId = targetBranchId,
                    DocumentType = vm.DocumentType,
                    PaymentCondition = vm.PaymentCondition,
                    InvoiceDate = invoiceDate,
                    DueDate = vm.PaymentCondition == PurchasePaymentCondition.Cash ? invoiceDate : vm.DueDate?.Date,
                    PointOfSale = posPart,
                    VoucherNumber = numPart,
                    ReferenceNumber = referenceNumber,
                    VoucherLetter = vm.VoucherLetter,
                    RelatedPurchaseId = vm.RelatedPurchaseId,
                    AffectsStock = affectsStock,
                    CostsIncludeVat = vm.CostsIncludeVat,
                    NetAmount = Math.Round(vm.NetAmount, 2),
                    ExemptAmount = Math.Round(vm.ExemptAmount, 2),
                    DiscountAmount = Math.Round(vm.DiscountAmount, 2),
                    VatAmount = Math.Round(vm.VatAmount, 2),
                    PerceptionsAmount = Math.Round(vm.PerceptionsAmount, 2),
                    InternalTaxesAmount = Math.Round(vm.InternalTaxesAmount, 2),
                    TotalAmount = totalAmount,
                    PaidAmount = 0m,
                    Notes = vm.Notes?.Trim(),
                    Date = DateTime.Now,
                    Status = isPending ? PurchaseStatus.Pending : PurchaseStatus.Received,
                    CreatedByUserId = user?.Id
                };

                if (vm.ImageFile != null && vm.ImageFile.Length > 0)
                {
                    string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "purchases");
                    if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

                    string safeFileName = Path.GetFileName(vm.ImageFile.FileName);
                    string uniqueFileName = Guid.NewGuid().ToString("N") + "_" + safeFileName;
                    string filePath = Path.Combine(uploadsFolder, uniqueFileName);
                    using (var fileStream = new FileStream(filePath, FileMode.Create))
                    {
                        await vm.ImageFile.CopyToAsync(fileStream);
                    }
                    purchase.ImageUrl = "/uploads/purchases/" + uniqueFileName;
                }

                _context.Purchases.Add(purchase);
                await _context.SaveChangesAsync();

                foreach (var dto in dtoItems)
                {
                    if (dto.Quantity <= 0) continue;
                    var item = new PurchaseItem
                    {
                        PurchaseId = purchase.Id,
                        ProductId = dto.ProductId,
                        Description = dto.Description,
                        Quantity = dto.Quantity,
                        ReceivedQuantity = isPending ? null : dto.Quantity,
                        UnitCost = dto.UnitCost,
                        DiscountPercent = dto.DiscountPercent,
                        VatRate = dto.VatRate,
                        VatAmount = Math.Round(dto.VatAmount, 2)
                    };
                    _context.PurchaseItems.Add(item);
                    purchase.Items.Add(item);
                }

                await _context.SaveChangesAsync();

                // Si es ingreso inmediato (o NC con devolución de stock), impactar stock y costos
                if (!isPending && affectsStock)
                {
                    await ApplyStockAndPricingAsync(purchase, targetBranchId, targetBranch, isCreditNote);
                }

                // Si es pago contado inmediato -> emitir Orden de Pago automática
                int? createdReceiptId = null;
                if (!isPending && !isCreditNote && vm.PaymentCondition == PurchasePaymentCondition.Cash && vm.PayNow && vm.PaymentMethodId.HasValue)
                {
                    string receiptNumber = await _accountService.GenerateNextReceiptNumberAsync();
                    var receipt = new PaymentReceipt
                    {
                        ReceiptNumber = receiptNumber,
                        Date = DateTime.Now,
                        PaymentDate = invoiceDate,
                        Amount = purchase.TotalAmount,
                        UnallocatedAmount = 0m,
                        Concept = $"Pago Contado {purchase.DocumentTypeShortLabel} {purchase.VoucherLetter} {purchase.ReferenceNumber}",
                        SupplierId = purchase.SupplierId,
                        PurchaseId = purchase.Id,
                        BranchId = targetBranchId,
                        PaymentMethodId = vm.PaymentMethodId.Value,
                        ReferenceNumber = vm.PaymentReference?.Trim(),
                        Status = PaymentReceiptStatus.Active,
                        UserId = user?.Id
                    };

                    receipt.Allocations.Add(new PaymentReceiptAllocation
                    {
                        PurchaseId = purchase.Id,
                        AmountApplied = purchase.TotalAmount
                    });

                    receipt.Lines.Add(new PaymentReceiptLine
                    {
                        PaymentMethodId = vm.PaymentMethodId.Value,
                        Amount = purchase.TotalAmount,
                        ReferenceNumber = vm.PaymentReference?.Trim(),
                        CheckStatus = CheckClearingStatus.None,
                        AffectsCentralCash = vm.AffectsCentralCash
                    });

                    _context.PaymentReceipts.Add(receipt);
                    purchase.PaidAmount = purchase.TotalAmount;

                    if (vm.AffectsCentralCash)
                    {
                        _context.CentralCashMovements.Add(new CentralCashMovement
                        {
                            Date = DateTime.Now,
                            Type = "Egreso",
                            Amount = purchase.TotalAmount,
                            Concept = $"Orden de Pago {receiptNumber} - Compra {purchase.VoucherLetter} {purchase.ReferenceNumber}",
                            UserId = user?.Id,
                            BranchId = targetBranchId,
                            PaymentReceipt = receipt
                        });
                    }

                    await _context.SaveChangesAsync();
                    createdReceiptId = receipt.Id;
                }

                await _context.SaveChangesAsync();

                // Recalcular saldo exacto del proveedor si no quedó pendiente
                if (!isPending)
                {
                    await _accountService.RecalculateSupplierBalanceAsync(purchase.SupplierId, saveChanges: true);
                }

                // Si proviene de una Orden de Compra, marcarla como convertida
                if (vm.PurchaseOrderId.HasValue)
                {
                    var po = await _context.PurchaseOrders.FindAsync(vm.PurchaseOrderId.Value);
                    if (po != null)
                    {
                        po.Status = PurchaseOrderStatus.Converted;
                        po.ConvertedPurchaseId = purchase.Id;
                        await _context.SaveChangesAsync();
                    }
                }

                await transaction.CommitAsync();

                return Json(new
                {
                    success = true,
                    purchaseId = purchase.Id,
                    paymentReceiptId = createdReceiptId,
                    message = isPending
                        ? "Pedido de compra guardado como pendiente de recepción."
                        : "Comprobante registrado correctamente."
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                return Json(new { success = false, message = "Error al guardar la compra: " + ex.Message });
            }
        }

        public async Task<IActionResult> Details(int id)
        {
            var purchase = await _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                    .ThenInclude(s => s!.TaxCondition)
                .Include(p => p.Branch)
                .Include(p => p.RelatedPurchase)
                .Include(p => p.CreatedByUser)
                .Include(p => p.Items)
                    .ThenInclude(i => i.Product)
                .Include(p => p.PaymentAllocations)
                    .ThenInclude(a => a.PaymentReceipt)
                        .ThenInclude(r => r!.Lines)
                            .ThenInclude(l => l.PaymentMethod)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null) return NotFound();
            return View(purchase);
        }

        [Authorize(Policy = Permissions.Purchases.Edit)]
        public async Task<IActionResult> Receive(int id)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .Include(p => p.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null || purchase.Status != PurchaseStatus.Pending) return NotFound();
            return View(purchase);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Receive(int id, List<PurchaseItemUpdateModel> receivedItems)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Items)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null || purchase.Status != PurchaseStatus.Pending) return NotFound();

            int targetBranchId = purchase.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
            purchase.BranchId = targetBranchId;
            var targetBranch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == targetBranchId);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                decimal newNet = 0m;
                decimal newVat = 0m;

                foreach (var itemUpdate in receivedItems)
                {
                    var item = purchase.Items.FirstOrDefault(i => i.Id == itemUpdate.Id);
                    if (item != null)
                    {
                        item.ReceivedQuantity = Math.Max(0m, itemUpdate.ReceivedQuantity);
                        decimal lineSubtotal = item.SubTotal;
                        if (purchase.CostsIncludeVat && item.VatRate > 0)
                        {
                            decimal netLine = Math.Round(lineSubtotal / (1m + item.VatRate / 100m), 2);
                            item.VatAmount = Math.Round(lineSubtotal - netLine, 2);
                            newNet += netLine;
                            newVat += item.VatAmount;
                        }
                        else
                        {
                            item.VatAmount = Math.Round(lineSubtotal * (item.VatRate / 100m), 2);
                            newNet += lineSubtotal;
                            newVat += item.VatAmount;
                        }
                    }
                }

                await ApplyStockAndPricingAsync(purchase, targetBranchId, targetBranch, purchase.DocumentType == PurchaseDocumentType.CreditNote);

                purchase.Status = PurchaseStatus.Received;
                purchase.Date = DateTime.Now; // Fecha real de llegada sin alterar InvoiceDate
                purchase.NetAmount = Math.Round(newNet, 2);
                purchase.VatAmount = Math.Round(newVat, 2);
                purchase.TotalAmount = Math.Round(
                    purchase.NetAmount + purchase.ExemptAmount - purchase.DiscountAmount + purchase.VatAmount + purchase.PerceptionsAmount + purchase.InternalTaxesAmount,
                    2);

                await _context.SaveChangesAsync();
                await _accountService.RecalculateSupplierBalanceAsync(purchase.SupplierId, saveChanges: true);
                await transaction.CommitAsync();

                TempData["Success"] = $"Compra #{purchase.Id} recibida. Stock, costos y cuenta corriente actualizados.";
                return RedirectToAction(nameof(Details), new { id = id });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                TempData["Error"] = "Error al recibir la compra: " + ex.Message;
                return RedirectToAction(nameof(Details), new { id = id });
            }
        }

        [HttpPost, ActionName("Delete")]
        [Authorize(Policy = Permissions.Purchases.Delete)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id, string? cancelReason)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Items)
                .Include(p => p.PaymentAllocations)
                    .ThenInclude(a => a.PaymentReceipt)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (purchase == null) return NotFound();
            if (purchase.Status == PurchaseStatus.Cancelled)
            {
                TempData["Message"] = "Este comprobante ya se encuentra anulado.";
                return RedirectToAction(nameof(Details), new { id });
            }

            // Bloquear anulación si tiene pagos activos imputados
            var activeAllocations = purchase.PaymentAllocations
                .Where(a => a.PaymentReceipt != null && a.PaymentReceipt.Status == PaymentReceiptStatus.Active)
                .ToList();

            if (activeAllocations.Any() || purchase.PaidAmount > 0.005m)
            {
                string ops = string.Join(", ", activeAllocations.Select(a => a.PaymentReceipt!.ReceiptNumber).Distinct());
                TempData["Error"] = string.IsNullOrEmpty(ops)
                    ? "No se puede anular esta factura porque tiene pagos imputados. Anulá primero las Órdenes de Pago asociadas."
                    : $"No se puede anular esta factura porque está imputada en las Órdenes de Pago: {ops}. Anulá esas OP primero.";
                return RedirectToAction(nameof(Details), new { id });
            }

            var user = await _userManager.GetUserAsync(User);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (purchase.Status == PurchaseStatus.Received && purchase.AffectsStock && purchase.Items.Any())
                {
                    int targetBranchId = purchase.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
                    bool wasCreditNote = purchase.DocumentType == PurchaseDocumentType.CreditNote;

                    foreach (var item in purchase.Items)
                    {
                        decimal qtyToReverse = item.ReceivedQuantity ?? item.Quantity;
                        if (qtyToReverse <= 0) continue;

                        await _stockService.AdjustStockAsync(
                            targetBranchId,
                            item.ProductId,
                            wasCreditNote ? qtyToReverse : -qtyToReverse,
                            wasCreditNote ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                            $"Anulación {purchase.DocumentTypeShortLabel} #{purchase.Id} ({purchase.ReferenceNumber})",
                            purchaseId: purchase.Id,
                            saveChanges: false);
                    }
                }

                // Soft-cancel auditable (nunca borrado físico que rompa trazabilidad)
                purchase.Status = PurchaseStatus.Cancelled;
                purchase.CancelledAt = DateTime.Now;
                purchase.CancelReason = string.IsNullOrWhiteSpace(cancelReason) ? "Anulación manual" : cancelReason.Trim();
                purchase.CancelledByUserId = user?.Id;

                await _context.SaveChangesAsync();
                await _accountService.RecalculateSupplierBalanceAsync(purchase.SupplierId, saveChanges: true);
                await transaction.CommitAsync();

                await _auditService.LogAsync(
                    "Compras",
                    "AnularCompra",
                    $"Anulación {purchase.DocumentTypeLabel} {purchase.VoucherLetter} {purchase.ReferenceNumber} (${purchase.TotalAmount:N2})",
                    entityName: "Purchase",
                    entityId: purchase.Id.ToString(),
                    details: $"Motivo: {purchase.CancelReason}",
                    severity: "Warning",
                    branchId: purchase.BranchId);

                TempData["Success"] = $"Comprobante {purchase.VoucherLetter} {purchase.ReferenceNumber} anulado correctamente.";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                TempData["Error"] = "Error al anular el comprobante: " + ex.Message;
                return RedirectToAction(nameof(Details), new { id });
            }
        }

        private async Task ApplyStockAndPricingAsync(
            Purchase purchase,
            int targetBranchId,
            Branch? targetBranch,
            bool isCreditNote)
        {
            foreach (var item in purchase.Items)
            {
                decimal qty = item.ReceivedQuantity ?? item.Quantity;
                if (qty <= 0) continue;

                var product = await _context.Products
                    .Include(p => p.VatRate)
                    .FirstOrDefaultAsync(p => p.Id == item.ProductId);

                if (product == null) continue;

                await _stockService.AdjustStockAsync(
                    targetBranchId,
                    product.Id,
                    isCreditNote ? -qty : qty,
                    isCreditNote ? MovementType.AdjustmentOut : MovementType.Purchase,
                    isCreditNote
                        ? $"Devolución NC #{purchase.Id} - Ref: {purchase.ReferenceNumber}"
                        : $"Recepción Compra #{purchase.Id} - Ref: {purchase.ReferenceNumber}",
                    purchaseId: purchase.Id,
                    saveChanges: false);

                // Solo actualizar costos y precios de venta en compras/ND (no en devoluciones NC)
                if (isCreditNote) continue;

                var bp = await _stockService.GetOrCreateBranchProductAsync(targetBranchId, product.Id);

                // Guardar snapshot previo antes de actualizar para el Asistente de Revisión de Precios
                if (!item.PreviousUnitCost.HasValue) item.PreviousUnitCost = bp.BaseCost;
                if (!item.PreviousSalePrice.HasValue) item.PreviousSalePrice = bp.Price;

                // Calcular costo unitario NETO real (descontando bonificación e IVA si el usuario cargó costos finales)
                decimal netUnitCost = item.UnitCost * (1m - (item.DiscountPercent / 100m));
                decimal effectiveVatRate = item.VatRate > 0 ? item.VatRate : (product.VatRate?.Rate ?? 0m);
                if (purchase.CostsIncludeVat && effectiveVatRate > 0)
                {
                    netUnitCost = netUnitCost / (1m + (effectiveVatRate / 100m));
                }
                netUnitCost = Math.Round(netUnitCost, 2);

                if (netUnitCost <= 0) continue;

                decimal vatMultiplier = 1m + ((product.VatRate?.Rate ?? 0m) / 100m);
                decimal margin = bp.ProfitMargin;
                decimal internalTax = bp.InternalTax;
                if (margin == 0 && bp.BaseCost == 0)
                {
                    var latestPrice = await _context.ProductPrices
                        .Where(pp => pp.ProductId == product.Id && (pp.BranchId == targetBranchId || pp.BranchId == null))
                        .OrderByDescending(pp => pp.UpdateDate)
                        .FirstOrDefaultAsync();
                    margin = latestPrice?.ProfitMargin ?? 0m;
                    internalTax = latestPrice?.InternalTax ?? 0m;
                }

                decimal profitMultiplier = 1m + (margin / 100m);
                decimal newPrice = Math.Round((netUnitCost * vatMultiplier * profitMultiplier) + internalTax, 2);

                bp.BaseCost = netUnitCost;
                bp.ProfitMargin = margin;
                bp.InternalTax = internalTax;
                if (newPrice > 0)
                {
                    bp.Price = newPrice;
                    bp.NeedsLabelPrint = true;
                }
                bp.LastModified = DateTime.Now;

                if (targetBranch?.IsMainBranch == true && newPrice > 0)
                {
                    product.Price = newPrice;
                    product.NeedsLabelPrint = true;
                }

                _context.ProductPrices.Add(new ProductPrice
                {
                    ProductId = product.Id,
                    BranchId = targetBranchId,
                    BaseCost = netUnitCost,
                    ProfitMargin = margin,
                    InternalTax = internalTax,
                    FinalPrice = bp.Price,
                    UpdateDate = DateTime.Now
                });
            }
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ParsePdf(IFormFile? pdfFile, int? branchId)
        {
            if (pdfFile == null || pdfFile.Length == 0)
            {
                return Json(new { success = false, message = "Seleccioná un archivo PDF." });
            }

            if (pdfFile.Length > 20 * 1024 * 1024)
            {
                return Json(new { success = false, message = "El archivo supera el límite de 20 MB." });
            }

            if (!pdfFile.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(pdfFile.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "El lector local solo procesa archivos PDF." });
            }

            string? ownCuit = _configuration["CompanyInfo:Cuit"];
            if (string.IsNullOrWhiteSpace(ownCuit))
            {
                ownCuit = await _context.SystemSettings
                    .AsNoTracking()
                    .Where(s => s.Key == "AfipCuit" || s.Key == "CompanyCuit")
                    .Select(s => s.Value)
                    .FirstOrDefaultAsync();
            }

            ParsedInvoicePdfResult parsed;
            using (var stream = pdfFile.OpenReadStream())
            {
                parsed = await _pdfParser.ParseAsync(stream, ownCuit);
            }

            if (!parsed.Success)
            {
                return Json(new { success = false, message = parsed.ErrorMessage ?? "No se pudo leer el PDF." });
            }

            // 1. Buscar proveedor por CUIT (o por nombre aproximado)
            Supplier? matchedSupplier = null;
            var allSuppliers = await _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .Where(s => s.IsActive)
                .ToListAsync();

            string? parsedCuitDigits = NormalizeDigitsOnly(parsed.SupplierCuit);
            if (!string.IsNullOrEmpty(parsedCuitDigits))
            {
                matchedSupplier = allSuppliers.FirstOrDefault(s => NormalizeDigitsOnly(s.TaxId) == parsedCuitDigits);
            }

            if (matchedSupplier == null && !string.IsNullOrWhiteSpace(parsed.SupplierNameGuess))
            {
                string normGuess = NormalizeText(parsed.SupplierNameGuess);
                if (normGuess.Length >= 4)
                {
                    matchedSupplier = allSuppliers.FirstOrDefault(s =>
                    {
                        var normName = NormalizeText(s.Name);
                        return normName.Contains(normGuess) || normGuess.Contains(normName);
                    });
                }
            }

            // 2. Verificar posible comprobante duplicado
            bool isDuplicate = false;
            if (matchedSupplier != null && !string.IsNullOrWhiteSpace(parsed.PointOfSale) && !string.IsNullOrWhiteSpace(parsed.VoucherNumber))
            {
                string refNum = $"{parsed.PointOfSale}-{parsed.VoucherNumber}";
                var docType = parsed.DocumentType ?? PurchaseDocumentType.Invoice;
                isDuplicate = await _context.Purchases.AnyAsync(p =>
                    p.Status != PurchaseStatus.Cancelled &&
                    p.SupplierId == matchedSupplier.Id &&
                    p.DocumentType == docType &&
                    p.VoucherLetter == parsed.VoucherLetter &&
                    p.ReferenceNumber == refNum);
            }

            // 3. Cruzar ítems extraídos con productos de GestionQ
            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(branchId);
            var matchedItems = new List<object>();
            var unmatchedItems = new List<object>();

            if (parsed.Items.Any())
            {
                var mappings = matchedSupplier != null
                    ? await _context.SupplierProductMappings
                        .AsNoTracking()
                        .Where(m => m.SupplierId == matchedSupplier.Id)
                        .ToListAsync()
                    : new List<SupplierProductMapping>();

                var products = await _context.Products
                    .AsNoTracking()
                    .Include(p => p.VatRate)
                    .Include(p => p.BranchProducts.Where(bp => bp.BranchId == targetBranchId))
                    .Where(p => p.IsActive && !p.IsDepartment)
                    .ToListAsync();

                var productById = products.ToDictionary(p => p.Id);
                var productTokens = products.ToDictionary(p => p.Id, p => Tokenize(p.Name));

                foreach (var item in parsed.Items)
                {
                    Product? found = null;
                    string matchType = "unmatched";
                    decimal unitsPerPack = 1m;
                    string normDesc = NormalizeText(item.Description);
                    string? normSku = string.IsNullOrWhiteSpace(item.SupplierSku) ? null : item.SupplierSku.Trim().ToUpperInvariant();

                    // Prioridad 1: Mapeo guardado por proveedor
                    SupplierProductMapping? map = null;
                    if (normSku != null)
                    {
                        map = mappings.FirstOrDefault(m => string.Equals(m.SupplierSku, normSku, StringComparison.OrdinalIgnoreCase));
                    }
                    if (map == null && !string.IsNullOrEmpty(normDesc))
                    {
                        map = mappings.FirstOrDefault(m => string.Equals(m.SupplierDescriptionNormalized, normDesc, StringComparison.OrdinalIgnoreCase));
                    }
                    if (map != null && productById.TryGetValue(map.ProductId, out var mappedProd))
                    {
                        found = mappedProd;
                        matchType = "mapped";
                        unitsPerPack = map.UnitsPerPack > 0 ? map.UnitsPerPack : 1m;
                    }

                    // Prioridad 2: Código de proveedor / Barcode / Código interno exacto
                    if (found == null && normSku != null)
                    {
                        found = products.FirstOrDefault(p =>
                            string.Equals(p.SupplierCode?.Trim(), normSku, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(p.Barcode?.Trim(), normSku, StringComparison.OrdinalIgnoreCase) ||
                            (int.TryParse(normSku, out int ic) && p.InternalCode == ic));
                        if (found != null) matchType = "exact";
                    }

                    // Prioridad 3: Similitud por palabras sobre el nombre del producto
                    if (found == null && normDesc.Length >= 4)
                    {
                        var itemTokens = Tokenize(item.Description);
                        if (itemTokens.Count > 0)
                        {
                            Product? best = null;
                            double bestScore = 0;
                            foreach (var p in products)
                            {
                                var pTokens = productTokens[p.Id];
                                if (pTokens.Count == 0) continue;
                                int inter = itemTokens.Intersect(pTokens).Count();
                                if (inter == 0) continue;
                                double score = (double)inter / Math.Max(itemTokens.Count, pTokens.Count);
                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    best = p;
                                }
                            }

                            if (best != null && bestScore >= 0.55)
                            {
                                found = best;
                                matchType = "suggested";
                            }
                        }
                    }

                    if (found != null)
                    {
                        var bp = found.BranchProducts.FirstOrDefault();
                        decimal prevCost = bp?.BaseCost ?? 0m;
                        decimal adjQty = Math.Round(item.Quantity * unitsPerPack, 3);
                        decimal adjUnitCost = unitsPerPack > 1m
                            ? Math.Round(item.UnitCost / unitsPerPack, 2)
                            : item.UnitCost;

                        matchedItems.Add(new
                        {
                            productId = found.Id,
                            name = found.Name,
                            quantity = adjQty,
                            unitCost = adjUnitCost,
                            previousBaseCost = prevCost,
                            discountPercent = item.DiscountPercent,
                            vatRate = item.VatRate > 0 ? item.VatRate : (found.VatRate?.Rate ?? 21m),
                            isPesable = found.IsPesable,
                            matchType,
                            unitsPerPack,
                            sourceSku = item.SupplierSku,
                            sourceDescription = item.Description
                        });
                    }
                    else
                    {
                        unmatchedItems.Add(new
                        {
                            supplierSku = item.SupplierSku,
                            description = item.Description,
                            quantity = item.Quantity,
                            unitCost = item.UnitCost,
                            discountPercent = item.DiscountPercent,
                            vatRate = item.VatRate,
                            lineSubtotal = item.LineSubtotal
                        });
                    }
                }
            }

            return Json(new
            {
                success = true,
                qrDetected = parsed.QrDetected,
                textDetected = parsed.TextDetected,
                appearsScannedImage = parsed.AppearsScannedImage,
                pageCount = parsed.PageCount,
                isDuplicate,
                supplierMatched = matchedSupplier != null,
                supplierId = matchedSupplier?.Id,
                supplierName = matchedSupplier?.Name ?? parsed.SupplierNameGuess,
                supplierCuit = parsed.SupplierCuit,
                documentType = (int)(parsed.DocumentType ?? PurchaseDocumentType.Invoice),
                voucherLetter = parsed.VoucherLetter,
                pointOfSale = parsed.PointOfSale,
                voucherNumber = parsed.VoucherNumber,
                invoiceDate = parsed.InvoiceDate?.ToString("yyyy-MM-dd"),
                dueDate = parsed.DueDate?.ToString("yyyy-MM-dd"),
                cae = parsed.Cae,
                costsIncludeVat = parsed.CostsIncludeVat,
                netAmount = parsed.NetAmount ?? 0m,
                exemptAmount = parsed.ExemptAmount ?? 0m,
                discountAmount = parsed.DiscountAmount ?? 0m,
                vatAmount = parsed.VatAmount ?? 0m,
                perceptionsAmount = parsed.PerceptionsAmount ?? 0m,
                internalTaxesAmount = parsed.InternalTaxesAmount ?? 0m,
                totalAmount = parsed.TotalAmount ?? 0m,
                matchedItems,
                unmatchedItems,
                warnings = parsed.Warnings
            });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveProductMapping([FromBody] SaveSupplierMappingDto dto)
        {
            if (dto.SupplierId <= 0 || dto.ProductId <= 0)
            {
                return Json(new { success = false, message = "Proveedor y producto son obligatorios." });
            }

            string? normSku = string.IsNullOrWhiteSpace(dto.SupplierSku) ? null : dto.SupplierSku.Trim().ToUpperInvariant();
            string? normDesc = string.IsNullOrWhiteSpace(dto.SupplierDescription) ? null : NormalizeText(dto.SupplierDescription);
            if (normSku == null && normDesc == null)
            {
                return Json(new { success = false, message = "Falta código o descripción del proveedor." });
            }

            var existing = await _context.SupplierProductMappings.FirstOrDefaultAsync(m =>
                m.SupplierId == dto.SupplierId &&
                ((normSku != null && m.SupplierSku == normSku) ||
                 (normSku == null && normDesc != null && m.SupplierDescriptionNormalized == normDesc)));

            decimal factor = dto.UnitsPerPack > 0 ? dto.UnitsPerPack : 1m;
            if (existing == null)
            {
                _context.SupplierProductMappings.Add(new SupplierProductMapping
                {
                    SupplierId = dto.SupplierId,
                    ProductId = dto.ProductId,
                    SupplierSku = normSku,
                    SupplierDescriptionNormalized = normDesc,
                    UnitsPerPack = factor,
                    LastUsedAt = DateTime.Now
                });
            }
            else
            {
                existing.ProductId = dto.ProductId;
                existing.SupplierSku = normSku ?? existing.SupplierSku;
                existing.SupplierDescriptionNormalized = normDesc ?? existing.SupplierDescriptionNormalized;
                existing.UnitsPerPack = factor;
                existing.LastUsedAt = DateTime.Now;
            }

            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [Authorize(Policy = Permissions.Purchases.Edit)]
        public async Task<IActionResult> PriceReview(int id)
        {
            var purchase = await _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .Include(p => p.Items)
                    .ThenInclude(i => i.Product)
                        .ThenInclude(pr => pr!.VatRate)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null) return NotFound();

            int branchId = purchase.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
            var productIds = purchase.Items.Select(i => i.ProductId).Distinct().ToList();
            var bpMap = await _context.BranchProducts
                .AsNoTracking()
                .Where(bp => bp.BranchId == branchId && productIds.Contains(bp.ProductId))
                .ToDictionaryAsync(bp => bp.ProductId);

            var rows = new List<PurchasePriceReviewRow>();
            foreach (var item in purchase.Items)
            {
                if (item.Product == null) continue;
                bpMap.TryGetValue(item.ProductId, out var bp);

                decimal netCost = item.UnitCost * (1m - (item.DiscountPercent / 100m));
                decimal vatRate = item.VatRate > 0 ? item.VatRate : (item.Product.VatRate?.Rate ?? 0m);
                if (purchase.CostsIncludeVat && vatRate > 0)
                    netCost = netCost / (1m + vatRate / 100m);
                netCost = Math.Round(netCost, 2);

                decimal prevCost = item.PreviousUnitCost ?? bp?.BaseCost ?? netCost;
                decimal prevPrice = item.PreviousSalePrice ?? bp?.Price ?? item.Product.Price;
                decimal currentMargin = bp?.ProfitMargin ?? 0m;
                decimal internalTax = bp?.InternalTax ?? 0m;

                decimal costVarPct = prevCost > 0.01m ? Math.Round(((netCost - prevCost) / prevCost) * 100m, 1) : 0m;
                decimal suggestedPrice = currentMargin > 0
                    ? Math.Round((netCost * (1m + vatRate / 100m) * (1m + currentMargin / 100m)) + internalTax, 2)
                    : (bp?.Price ?? prevPrice);

                rows.Add(new PurchasePriceReviewRow
                {
                    ProductId = item.ProductId,
                    ProductName = item.Product.Name,
                    Barcode = item.Product.Barcode ?? item.Product.InternalCode.ToString("D5"),
                    PreviousCost = prevCost,
                    NewNetCost = netCost,
                    CostVariationPct = costVarPct,
                    VatRate = vatRate,
                    InternalTax = internalTax,
                    ProfitMargin = currentMargin,
                    PreviousSalePrice = prevPrice,
                    CurrentSalePrice = bp?.Price ?? prevPrice,
                    SuggestedSalePrice = suggestedPrice,
                    Apply = Math.Abs(costVarPct) >= 0.5m || Math.Abs(suggestedPrice - (bp?.Price ?? prevPrice)) >= 0.5m
                });
            }

            ViewBag.Purchase = purchase;
            ViewBag.BranchId = branchId;
            ViewBag.BranchesCount = await _context.Branches.CountAsync(b => b.IsActive);
            return View(rows);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyPriceReview(int purchaseId, bool applyAllBranches, bool markLabels, List<PurchasePriceApplyInput> items)
        {
            var purchase = await _context.Purchases.AsNoTracking().FirstOrDefaultAsync(p => p.Id == purchaseId);
            if (purchase == null) return NotFound();

            int targetBranchId = purchase.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
            var branches = applyAllBranches
                ? await _context.Branches.Where(b => b.IsActive).ToListAsync()
                : await _context.Branches.Where(b => b.Id == targetBranchId).ToListAsync();

            var toApply = items.Where(i => i.Apply && i.NewSalePrice > 0).ToList();
            if (!toApply.Any())
            {
                TempData["Message"] = "No seleccionaste productos para actualizar.";
                return RedirectToAction(nameof(Details), new { id = purchaseId });
            }

            int updatedCount = 0;
            foreach (var row in toApply)
            {
                var product = await _context.Products.FindAsync(row.ProductId);
                if (product == null) continue;

                foreach (var br in branches)
                {
                    var bp = await _stockService.GetOrCreateBranchProductAsync(br.Id, product.Id);
                    decimal oldPrice = bp.Price;

                    bp.BaseCost = Math.Round(row.NewNetCost, 2);
                    bp.ProfitMargin = Math.Round(row.ProfitMargin, 2);
                    bp.Price = Math.Round(row.NewSalePrice, 2);
                    if (markLabels) bp.NeedsLabelPrint = true;
                    bp.LastModified = DateTime.Now;

                    if (br.IsMainBranch)
                    {
                        product.Price = bp.Price;
                        if (markLabels) product.NeedsLabelPrint = true;
                    }

                    _context.ProductPrices.Add(new ProductPrice
                    {
                        ProductId = product.Id,
                        BranchId = br.Id,
                        BaseCost = bp.BaseCost,
                        ProfitMargin = bp.ProfitMargin,
                        InternalTax = bp.InternalTax,
                        FinalPrice = bp.Price,
                        UpdateDate = DateTime.Now
                    });

                    if (Math.Abs(oldPrice - bp.Price) >= 0.01m)
                    {
                        _context.ProductChangeLogs.Add(new ProductChangeLog
                        {
                            ProductId = product.Id,
                            BranchId = br.Id,
                            ProductName = product.Name,
                            ChangeDescription = $"Asistente Precios Compra #{purchaseId}: ${oldPrice:N2} → ${bp.Price:N2} (Costo ${bp.BaseCost:N2}, Margen {bp.ProfitMargin:0.##}%)",
                            DateChanged = DateTime.Now
                        });
                    }
                }
                updatedCount++;
            }

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Precios",
                "AsistenteCompra",
                $"Actualización de {updatedCount} producto(s) desde Compra #{purchaseId} ({(applyAllBranches ? "Todas las sucursales" : "Sucursal compra")})",
                entityName: "Purchase",
                entityId: purchaseId.ToString(),
                severity: "Info",
                branchId: targetBranchId);

            TempData["Success"] = $"Se actualizaron los precios de {updatedCount} producto(s){(markLabels ? " y se marcaron para imprimir etiquetas de góndola." : ".")}";
            return RedirectToAction(nameof(Details), new { id = purchaseId });
        }

        private static string? NormalizeDigitsOnly(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var d = new string(value.Where(char.IsDigit).ToArray());
            return string.IsNullOrEmpty(d) ? null : d;
        }

        private static string NormalizeText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var decomposed = value.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : ' ');
                }
            }
            return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private static HashSet<string> Tokenize(string? value)
        {
            var norm = NormalizeText(value);
            return norm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 2)
                .ToHashSet();
        }
    }

    public class SaveSupplierMappingDto
    {
        public int SupplierId { get; set; }
        public int ProductId { get; set; }
        public string? SupplierSku { get; set; }
        public string? SupplierDescription { get; set; }
        public decimal UnitsPerPack { get; set; } = 1m;
    }

    public class PurchaseItemUpdateModel
    {
        public int Id { get; set; }
        public decimal ReceivedQuantity { get; set; }
    }

    public class PurchasePriceReviewRow
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public decimal PreviousCost { get; set; }
        public decimal NewNetCost { get; set; }
        public decimal CostVariationPct { get; set; }
        public decimal VatRate { get; set; }
        public decimal InternalTax { get; set; }
        public decimal ProfitMargin { get; set; }
        public decimal PreviousSalePrice { get; set; }
        public decimal CurrentSalePrice { get; set; }
        public decimal SuggestedSalePrice { get; set; }
        public bool Apply { get; set; }
    }

    public class PurchasePriceApplyInput
    {
        public int ProductId { get; set; }
        public bool Apply { get; set; }
        public decimal NewNetCost { get; set; }
        public decimal ProfitMargin { get; set; }
        public decimal NewSalePrice { get; set; }
    }
}
