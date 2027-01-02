using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.SupplierPayments.View)]
    public class PaymentReceiptsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IBranchContextService _branchContext;
        private readonly ISupplierAccountService _accountService;
        private readonly IConfiguration _configuration;
        private readonly IAuditService _auditService;

        public PaymentReceiptsController(
            ApplicationDbContext context,
            UserManager<IdentityUser> userManager,
            IBranchContextService branchContext,
            ISupplierAccountService accountService,
            IConfiguration configuration,
            IAuditService auditService)
        {
            _context = context;
            _userManager = userManager;
            _branchContext = branchContext;
            _accountService = accountService;
            _configuration = configuration;
            _auditService = auditService;
        }

        public async Task<IActionResult> Index(
            string? q,
            int? supplierId,
            string? statusFilter,
            DateTime? fromDate,
            DateTime? toDate,
            int page = 1,
            int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            var query = _context.PaymentReceipts
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .Include(p => p.PaymentMethod)
                .Include(p => p.User)
                .Include(p => p.Lines)
                    .ThenInclude(l => l.PaymentMethod)
                .Include(p => p.Allocations)
                    .ThenInclude(a => a.Purchase)
                .AsQueryable();

            if (currentBranchId.HasValue)
            {
                query = query.Where(r => r.BranchId == currentBranchId.Value);
            }

            if (supplierId.HasValue)
            {
                query = query.Where(r => r.SupplierId == supplierId.Value);
            }

            if (fromDate.HasValue)
            {
                var start = fromDate.Value.Date;
                query = query.Where(r => (r.PaymentDate.Year > 2000 ? r.PaymentDate : r.Date) >= start);
            }

            if (toDate.HasValue)
            {
                var end = toDate.Value.Date.AddDays(1);
                query = query.Where(r => (r.PaymentDate.Year > 2000 ? r.PaymentDate : r.Date) < end);
            }

            if (statusFilter == "cancelled")
            {
                query = query.Where(r => r.Status == PaymentReceiptStatus.Cancelled);
            }
            else if (statusFilter == "all")
            {
                // todos
            }
            else
            {
                query = query.Where(r => r.Status == PaymentReceiptStatus.Active);
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(r =>
                    r.ReceiptNumber.Contains(term) ||
                    r.Concept.Contains(term) ||
                    (r.ReferenceNumber != null && r.ReferenceNumber.Contains(term)) ||
                    (r.Supplier != null && r.Supplier.Name.Contains(term)));
            }

            var kpiRows = await query
                .Select(r => new { r.Status, r.Amount, r.UnallocatedAmount })
                .ToListAsync();

            int totalItems = kpiRows.Count;
            var receipts = await query
                .OrderByDescending(r => r.PaymentDate.Year > 2000 ? r.PaymentDate : r.Date)
                .ThenByDescending(r => r.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pendingChecksAmount = await _context.PaymentReceiptLines
                .AsNoTracking()
                .Where(l => l.CheckStatus == CheckClearingStatus.Pending &&
                            l.PaymentReceipt != null &&
                            l.PaymentReceipt.Status == PaymentReceiptStatus.Active &&
                            (!currentBranchId.HasValue || l.PaymentReceipt.BranchId == currentBranchId.Value))
                .SumAsync(l => (decimal?)l.Amount) ?? 0m;

            ViewBag.SearchQuery = q;
            ViewBag.SupplierId = supplierId;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.FromDate = fromDate;
            ViewBag.ToDate = toDate;
            ViewBag.Suppliers = await _context.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
            ViewBag.KpiTotalPaid = kpiRows.Where(x => x.Status == PaymentReceiptStatus.Active).Sum(x => x.Amount);
            ViewBag.KpiCount = kpiRows.Count(x => x.Status == PaymentReceiptStatus.Active);
            ViewBag.KpiUnallocated = kpiRows.Where(x => x.Status == PaymentReceiptStatus.Active).Sum(x => x.UnallocatedAmount);
            ViewBag.KpiPendingChecks = pendingChecksAmount;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };

            return View(receipts);
        }

        [Authorize(Policy = Permissions.SupplierPayments.Create)]
        public async Task<IActionResult> Create(int? supplierId, int? purchaseId, string? purchaseIds)
        {
            var preselectedIds = new List<int>();
            if (purchaseId.HasValue) preselectedIds.Add(purchaseId.Value);
            if (!string.IsNullOrWhiteSpace(purchaseIds))
            {
                foreach (var part in purchaseIds.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(part.Trim(), out int pid) && !preselectedIds.Contains(pid))
                        preselectedIds.Add(pid);
                }
            }

            if (!supplierId.HasValue && preselectedIds.Any())
            {
                supplierId = await _context.Purchases
                    .AsNoTracking()
                    .Where(p => p.Id == preselectedIds[0])
                    .Select(p => (int?)p.SupplierId)
                    .FirstOrDefaultAsync();
            }

            ViewBag.Suppliers = await _context.Suppliers
                .AsNoTracking()
                .Where(s => s.IsActive || s.Balance != 0)
                .OrderBy(s => s.Name)
                .ToListAsync();
            ViewBag.PaymentMethods = await _context.PaymentMethods
                .AsNoTracking()
                .Where(m => m.IsActive)
                .OrderBy(m => m.Name)
                .ToListAsync();
            ViewBag.Branches = await _branchContext.GetAccessibleBranchesAsync();
            ViewBag.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.PreselectedSupplierId = supplierId;
            ViewBag.PreselectedPurchaseIds = preselectedIds;

            return View();
        }

        [HttpPost]
        [Authorize(Policy = Permissions.SupplierPayments.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] CreatePaymentReceiptViewModel vm)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false, message = "Sesión expirada. Volvé a iniciar sesión." });

            var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var lines = JsonSerializer.Deserialize<List<PaymentLineInputDto>>(
                string.IsNullOrWhiteSpace(vm.LinesJson) ? "[]" : vm.LinesJson, jsonOpts) ?? new();
            var allocations = JsonSerializer.Deserialize<List<PaymentAllocationInputDto>>(
                string.IsNullOrWhiteSpace(vm.AllocationsJson) ? "[]" : vm.AllocationsJson, jsonOpts) ?? new();

            lines = lines.Where(l => l.PaymentMethodId > 0 && l.Amount > 0.005m).ToList();
            allocations = allocations.Where(a => a.PurchaseId > 0 && a.AmountApplied > 0.005m).ToList();

            if (!lines.Any())
            {
                return Json(new { success = false, message = "Agregá al menos un medio de pago con monto mayor a $0." });
            }

            if (string.IsNullOrWhiteSpace(vm.Concept))
            {
                return Json(new { success = false, message = "Ingresá un concepto para la Orden de Pago." });
            }

            decimal totalPaid = Math.Round(lines.Sum(l => l.Amount), 2);
            decimal totalAllocated = Math.Round(allocations.Sum(a => a.AmountApplied), 2);

            if (totalAllocated > totalPaid + 0.01m)
            {
                return Json(new { success = false, message = $"El monto imputado a facturas (${totalAllocated:N2}) no puede superar el total abonado (${totalPaid:N2})." });
            }

            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(vm.BranchId);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var purchasesToUpdate = new List<(Purchase Purchase, decimal Applied)>();

                if (allocations.Any())
                {
                    if (!vm.SupplierId.HasValue)
                    {
                        return Json(new { success = false, message = "Para imputar facturas debés seleccionar un proveedor." });
                    }

                    var purchaseIds = allocations.Select(a => a.PurchaseId).Distinct().ToList();
                    var dbPurchases = await _context.Purchases
                        .Where(p => purchaseIds.Contains(p.Id))
                        .ToDictionaryAsync(p => p.Id);

                    foreach (var alloc in allocations)
                    {
                        if (!dbPurchases.TryGetValue(alloc.PurchaseId, out var pur))
                        {
                            return Json(new { success = false, message = $"La factura #{alloc.PurchaseId} no existe." });
                        }
                        if (pur.SupplierId != vm.SupplierId.Value)
                        {
                            return Json(new { success = false, message = $"La factura {pur.ReferenceNumber} pertenece a otro proveedor." });
                        }
                        if (pur.Status != PurchaseStatus.Received)
                        {
                            return Json(new { success = false, message = $"La factura {pur.ReferenceNumber} aún no fue recibida o está anulada." });
                        }

                        decimal pending = Math.Round(pur.TotalAmount - pur.PaidAmount, 2);
                        decimal applied = Math.Round(alloc.AmountApplied, 2);
                        if (applied > pending + 0.02m)
                        {
                            return Json(new { success = false, message = $"El monto a imputar (${applied:N2}) supera el saldo pendiente (${pending:N2}) de la factura {pur.ReferenceNumber}." });
                        }
                        applied = Math.Min(applied, pending);
                        purchasesToUpdate.Add((pur, applied));
                    }
                }

                string receiptNumber = await _accountService.GenerateNextReceiptNumberAsync();
                var paymentDate = vm.PaymentDate.Year > 2000 ? vm.PaymentDate.Date : DateTime.Today;
                var firstLine = lines.First();
                decimal unallocated = vm.SupplierId.HasValue ? Math.Max(0m, Math.Round(totalPaid - purchasesToUpdate.Sum(x => x.Applied), 2)) : 0m;

                var receipt = new PaymentReceipt
                {
                    ReceiptNumber = receiptNumber,
                    Date = DateTime.Now,
                    PaymentDate = paymentDate,
                    Amount = totalPaid,
                    UnallocatedAmount = unallocated,
                    Concept = vm.Concept.Trim(),
                    SupplierId = vm.SupplierId,
                    PurchaseId = purchasesToUpdate.Count == 1 ? purchasesToUpdate[0].Purchase.Id : null,
                    BranchId = targetBranchId,
                    PaymentMethodId = firstLine.PaymentMethodId,
                    ReferenceNumber = firstLine.ReferenceNumber?.Trim(),
                    CheckNumber = firstLine.CheckNumber?.Trim(),
                    CheckBank = firstLine.CheckBank?.Trim(),
                    CheckDueDate = firstLine.CheckDueDate,
                    Notes = vm.Notes?.Trim(),
                    Status = PaymentReceiptStatus.Active,
                    UserId = user.Id
                };

                foreach (var (pur, applied) in purchasesToUpdate)
                {
                    receipt.Allocations.Add(new PaymentReceiptAllocation
                    {
                        PurchaseId = pur.Id,
                        AmountApplied = applied
                    });
                    pur.PaidAmount = Math.Round(pur.PaidAmount + applied, 2);
                }

                decimal cashOutflowAmount = 0m;
                foreach (var l in lines)
                {
                    bool hasCheck = !string.IsNullOrWhiteSpace(l.CheckNumber);
                    receipt.Lines.Add(new PaymentReceiptLine
                    {
                        PaymentMethodId = l.PaymentMethodId,
                        Amount = Math.Round(l.Amount, 2),
                        ReferenceNumber = l.ReferenceNumber?.Trim(),
                        CheckNumber = l.CheckNumber?.Trim(),
                        CheckBank = l.CheckBank?.Trim(),
                        CheckDueDate = l.CheckDueDate,
                        CheckStatus = hasCheck ? CheckClearingStatus.Pending : CheckClearingStatus.None,
                        AffectsCentralCash = l.AffectsCentralCash,
                        Notes = l.Notes?.Trim()
                    });

                    if (l.AffectsCentralCash)
                    {
                        cashOutflowAmount += Math.Round(l.Amount, 2);
                    }
                }

                _context.PaymentReceipts.Add(receipt);

                if (cashOutflowAmount > 0.005m)
                {
                    string supplierSuffix = "";
                    if (vm.SupplierId.HasValue)
                    {
                        var supName = await _context.Suppliers
                            .AsNoTracking()
                            .Where(s => s.Id == vm.SupplierId.Value)
                            .Select(s => s.Name)
                            .FirstOrDefaultAsync();
                        if (!string.IsNullOrEmpty(supName)) supplierSuffix = $" ({supName})";
                    }

                    _context.CentralCashMovements.Add(new CentralCashMovement
                    {
                        Date = DateTime.Now,
                        Type = "Egreso",
                        Amount = Math.Round(cashOutflowAmount, 2),
                        Concept = $"Orden de Pago {receiptNumber}{supplierSuffix} - {receipt.Concept}",
                        UserId = user.Id,
                        BranchId = targetBranchId,
                        PaymentReceipt = receipt
                    });
                }

                await _context.SaveChangesAsync();

                if (vm.SupplierId.HasValue)
                {
                    await _accountService.RecalculateSupplierBalanceAsync(vm.SupplierId.Value, saveChanges: true);
                }

                await tx.CommitAsync();

                return Json(new
                {
                    success = true,
                    receiptId = receipt.Id,
                    receiptNumber = receipt.ReceiptNumber,
                    supplierId = receipt.SupplierId
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return Json(new { success = false, message = "Error al registrar la Orden de Pago: " + ex.Message });
            }
        }

        [HttpPost]
        [Authorize(Policy = Permissions.SupplierPayments.Delete)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? cancelReason, string? returnUrl)
        {
            var receipt = await _context.PaymentReceipts
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Purchase)
                .Include(r => r.Lines)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (receipt == null) return NotFound();
            if (receipt.Status == PaymentReceiptStatus.Cancelled)
            {
                TempData["Message"] = "Esta Orden de Pago ya se encuentra anulada.";
                return RedirectToReturn(returnUrl, receipt.SupplierId);
            }

            var user = await _userManager.GetUserAsync(User);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Revertir PaidAmount en facturas imputadas
                if (receipt.Allocations.Any())
                {
                    foreach (var alloc in receipt.Allocations)
                    {
                        if (alloc.Purchase != null)
                        {
                            alloc.Purchase.PaidAmount = Math.Max(0m, Math.Round(alloc.Purchase.PaidAmount - alloc.AmountApplied, 2));
                        }
                    }
                }
                else if (receipt.PurchaseId.HasValue)
                {
                    var legacyPur = await _context.Purchases.FindAsync(receipt.PurchaseId.Value);
                    if (legacyPur != null)
                    {
                        legacyPur.PaidAmount = Math.Max(0m, Math.Round(legacyPur.PaidAmount - receipt.Amount, 2));
                    }
                }

                // 2. Marcar cheques asociados como None/Cancelados y marcar OP anulada
                foreach (var line in receipt.Lines)
                {
                    if (line.CheckStatus == CheckClearingStatus.Pending)
                    {
                        line.CheckStatus = CheckClearingStatus.None;
                    }
                }

                receipt.Status = PaymentReceiptStatus.Cancelled;
                receipt.CancelledAt = DateTime.Now;
                receipt.CancelReason = string.IsNullOrWhiteSpace(cancelReason) ? "Anulación manual" : cancelReason.Trim();
                receipt.CancelledByUserId = user?.Id;

                // 3. Contra-asiento en Caja Central si hubo egreso original
                var originalCashMovements = await _context.CentralCashMovements
                    .Where(m => m.PaymentReceiptId == receipt.Id && m.Type == "Egreso")
                    .ToListAsync();

                decimal cashToRevert = originalCashMovements.Sum(m => m.Amount);
                if (cashToRevert > 0.005m)
                {
                    int branchId = originalCashMovements.First().BranchId
                                   ?? receipt.BranchId
                                   ?? await _branchContext.GetEffectiveWriteBranchIdAsync();

                    _context.CentralCashMovements.Add(new CentralCashMovement
                    {
                        Date = DateTime.Now,
                        Type = "Ingreso",
                        Amount = Math.Round(cashToRevert, 2),
                        Concept = $"Anulación Orden de Pago {receipt.ReceiptNumber} ({receipt.CancelReason})",
                        UserId = user?.Id,
                        BranchId = branchId,
                        PaymentReceiptId = receipt.Id
                    });
                }

                await _context.SaveChangesAsync();

                if (receipt.SupplierId.HasValue)
                {
                    await _accountService.RecalculateSupplierBalanceAsync(receipt.SupplierId.Value, saveChanges: true);
                }

                await tx.CommitAsync();

                await _auditService.LogAsync(
                    "Proveedores",
                    "AnularOrdenPago",
                    $"Anulación Orden de Pago {receipt.ReceiptNumber} por ${receipt.Amount:N2}",
                    entityName: "PaymentReceipt",
                    entityId: receipt.Id.ToString(),
                    details: $"Motivo: {receipt.CancelReason}",
                    severity: "Warning",
                    branchId: receipt.BranchId);

                TempData["Success"] = $"Orden de Pago {receipt.ReceiptNumber} anulada. Saldos y Caja Central revertidos correctamente.";
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "Error al anular la Orden de Pago: " + ex.Message;
            }

            return RedirectToReturn(returnUrl, receipt.SupplierId);
        }

        public async Task<IActionResult> Print(int id)
        {
            var receipt = await _context.PaymentReceipts
                .AsNoTracking()
                .Include(r => r.Supplier)
                    .ThenInclude(s => s!.TaxCondition)
                .Include(r => r.Branch)
                .Include(r => r.PaymentMethod)
                .Include(r => r.User)
                .Include(r => r.Purchase)
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Purchase)
                .Include(r => r.Lines)
                    .ThenInclude(l => l.PaymentMethod)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (receipt == null) return NotFound();

            ViewBag.CompanyName = _configuration["CompanyInfo:FantasyName"] ?? _configuration["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyCuit = _configuration["CompanyInfo:Cuit"] ?? "";
            ViewBag.CompanyAddress = _configuration["CompanyInfo:Address"] ?? "";

            return View(receipt);
        }

        private IActionResult RedirectToReturn(string? returnUrl, int? supplierId)
        {
            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }
            if (supplierId.HasValue)
            {
                return RedirectToAction("Details", "Suppliers", new { id = supplierId.Value, tab = "payments" });
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
