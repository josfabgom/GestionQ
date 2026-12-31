using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;

using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Purchases.View)]
    public class PurchasesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;

        public PurchasesController(
            ApplicationDbContext context,
            IWebHostEnvironment env,
            IBranchContextService branchContext,
            IStockService stockService)
        {
            _context = context;
            _env = env;
            _branchContext = branchContext;
            _stockService = stockService;
        }

        public async Task<IActionResult> Index(string? q, string? statusFilter, int page = 1, int pageSize = 50)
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

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(p =>
                    (p.ReferenceNumber != null && p.ReferenceNumber.Contains(term)) ||
                    (p.Supplier != null && p.Supplier.Name.Contains(term)));
            }

            if (statusFilter == "pending")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Pending);
            }
            else if (statusFilter == "received")
            {
                query = query.Where(p => p.Status == PurchaseStatus.Received);
            }

            int totalItems = await query.CountAsync();
            var purchases = await query
                .OrderByDescending(p => p.Date)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.Pagination = new Models.PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(purchases);
        }
        [Authorize(Policy = Permissions.Purchases.Create)]

        public async Task<IActionResult> Create()
        {
            ViewBag.Suppliers = await _context.Suppliers.Where(s => s.IsActive).ToListAsync();
            ViewBag.Branches = await _branchContext.GetAccessibleBranchesAsync();
            ViewBag.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            return View();
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] Models.PurchaseViewModel vm)
        {
            var items = System.Text.Json.JsonSerializer.Deserialize<List<PurchaseItem>>(vm.ItemsJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (items == null || !items.Any())
            {
                return Json(new { success = false, message = "La compra no tiene items" });
            }

            // Validar duplicado de comprobante para el mismo proveedor
            if (!string.IsNullOrEmpty(vm.ReferenceNumber))
            {
                bool exists = await _context.Purchases.AnyAsync(p => 
                    p.SupplierId == vm.SupplierId && 
                    p.ReferenceNumber == vm.ReferenceNumber);
                
                if (exists)
                {
                    return Json(new { success = false, message = $"El comprobante Nro {vm.ReferenceNumber} ya existe para este proveedor." });
                }
            }
            else
            {
                // Generar número interno
                var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "NextInternalSupplierNumber");
                int nextNum = 1;
                if (setting != null && int.TryParse(setting.Value, out var num))
                {
                    nextNum = num;
                }
                
                vm.ReferenceNumber = "INT-" + nextNum.ToString("D8");
                
                // Actualizar configuración
                if (setting == null)
                {
                    _context.SystemSettings.Add(new SystemSetting { Key = "NextInternalSupplierNumber", Value = (nextNum + 1).ToString() });
                }
                else
                {
                    setting.Value = (nextNum + 1).ToString();
                }
            }

            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(vm.BranchId);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var purchase = new Purchase
                {
                    SupplierId = vm.SupplierId,
                    BranchId = targetBranchId,
                    ReferenceNumber = vm.ReferenceNumber,
                    VoucherLetter = vm.VoucherLetter,
                    Notes = vm.Notes,
                    Date = DateTime.Now,
                    TotalAmount = items.Sum(i => i.Quantity * i.UnitCost),
                    Status = PurchaseStatus.Pending
                };

                if (vm.ImageFile != null)
                {
                    string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "purchases");
                    if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);
                    
                    string uniqueFileName = Guid.NewGuid().ToString() + "_" + vm.ImageFile.FileName;
                    string filePath = Path.Combine(uploadsFolder, uniqueFileName);
                    using (var fileStream = new FileStream(filePath, FileMode.Create))
                    {
                        await vm.ImageFile.CopyToAsync(fileStream);
                    }
                    purchase.ImageUrl = "/uploads/purchases/" + uniqueFileName;
                }

                _context.Purchases.Add(purchase);
                await _context.SaveChangesAsync();

                foreach (var item in items)
                {
                    item.PurchaseId = purchase.Id;
                    _context.PurchaseItems.Add(item);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return Json(new { success = true, purchaseId = purchase.Id });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                return Json(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> Details(int id)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Supplier)
                .Include(p => p.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null) return NotFound();
            return View(purchase);
        }

        public async Task<IActionResult> Receive(int id)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Supplier)
                .Include(p => p.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null || purchase.Status != PurchaseStatus.Pending) return NotFound();
            return View(purchase);
        }

        [HttpPost]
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
                foreach (var itemUpdate in receivedItems)
                {
                    var item = purchase.Items.FirstOrDefault(i => i.Id == itemUpdate.Id);
                    if (item != null)
                    {
                        item.ReceivedQuantity = itemUpdate.ReceivedQuantity;

                        var product = await _context.Products.Include(p => p.VatRate).FirstOrDefaultAsync(p => p.Id == item.ProductId);
                        if (product != null)
                        {
                            await _stockService.AdjustStockAsync(
                                targetBranchId,
                                product.Id,
                                itemUpdate.ReceivedQuantity,
                                MovementType.Purchase,
                                $"Recepción Compra #{purchase.Id} - Ref: {purchase.ReferenceNumber}",
                                purchaseId: purchase.Id,
                                saveChanges: false);

                            var bp = await _stockService.GetOrCreateBranchProductAsync(targetBranchId, product.Id);

                            // Actualizar costo y precio en la sucursal que recibió la compra
                            decimal vatMultiplier = 1 + ((product.VatRate?.Rate ?? 0) / 100);
                            decimal margin = bp.ProfitMargin;
                            decimal internalTax = bp.InternalTax;
                            if (margin == 0 && bp.BaseCost == 0)
                            {
                                var latestPrice = await _context.ProductPrices
                                    .Where(pp => pp.ProductId == product.Id && (pp.BranchId == targetBranchId || pp.BranchId == null))
                                    .OrderByDescending(pp => pp.UpdateDate)
                                    .FirstOrDefaultAsync();
                                margin = latestPrice?.ProfitMargin ?? 0;
                                internalTax = latestPrice?.InternalTax ?? 0;
                            }

                            decimal profitMultiplier = 1 + (margin / 100);
                            decimal newPrice = Math.Round((item.UnitCost * vatMultiplier * profitMultiplier) + internalTax, 2);

                            bp.BaseCost = item.UnitCost;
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
                                BaseCost = item.UnitCost,
                                ProfitMargin = margin,
                                InternalTax = internalTax,
                                FinalPrice = bp.Price,
                                UpdateDate = DateTime.Now
                            });
                        }
                    }
                }

                purchase.Status = PurchaseStatus.Received;
                purchase.Date = DateTime.Now; // Update date to arrival date
                
                // Actualizar saldo del proveedor (sumar la deuda por lo recibido)
                var supplier = await _context.Suppliers.FindAsync(purchase.SupplierId);
                if (supplier != null)
                {
                    // Recalcular TotalAmount en base a lo recibido realmente
                    decimal actualTotal = purchase.Items.Sum(i => (i.ReceivedQuantity ?? i.Quantity) * i.UnitCost);
                    purchase.TotalAmount = actualTotal;
                    supplier.Balance += actualTotal;
                    _context.Suppliers.Update(supplier);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return RedirectToAction(nameof(Details), new { id = id });
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Items)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (purchase == null) return NotFound();

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // If it was received, we must reverse the stock in the purchase's branch
                if (purchase.Status == PurchaseStatus.Received)
                {
                    int targetBranchId = purchase.BranchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();
                    foreach (var item in purchase.Items)
                    {
                        decimal qtyToReverse = item.ReceivedQuantity ?? item.Quantity;
                        await _stockService.AdjustStockAsync(
                            targetBranchId,
                            item.ProductId,
                            -qtyToReverse,
                            MovementType.AdjustmentOut,
                            $"Anulación Compra #{purchase.Id} ({purchase.ReferenceNumber})",
                            saveChanges: false);
                    }

                    // Restar deuda al proveedor
                    var supplier = await _context.Suppliers.FindAsync(purchase.SupplierId);
                    if (supplier != null)
                    {
                        supplier.Balance -= purchase.TotalAmount;
                        _context.Suppliers.Update(supplier);
                    }
                }

                _context.Purchases.Remove(purchase);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return RedirectToAction(nameof(Index));
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                return BadRequest("Error al intentar anular la compra. Verifique que no existan dependencias.");
            }
        }

        private bool PurchaseExists(int id)
        {
            return _context.Purchases.Any(e => e.Id == id);
        }
    }

    public class PurchaseItemUpdateModel
    {
        public int Id { get; set; }
        public decimal ReceivedQuantity { get; set; }
    }
}
