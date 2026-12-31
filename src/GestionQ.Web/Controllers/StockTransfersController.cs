using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Transfers.View)]
    public class StockTransfersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;
        private readonly ITransferRemitoPdfGenerator _pdfGenerator;
        private readonly IConfiguration _config;

        public StockTransfersController(
            ApplicationDbContext context,
            IBranchContextService branchContext,
            IStockService stockService,
            ITransferRemitoPdfGenerator pdfGenerator,
            IConfiguration config)
        {
            _context = context;
            _branchContext = branchContext;
            _stockService = stockService;
            _pdfGenerator = pdfGenerator;
            _config = config;
        }

        public async Task<IActionResult> Index(StockTransferStatus? status = null, string? q = null)
        {
            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            var query = _context.StockTransfers
                .AsNoTracking()
                .Include(t => t.OriginBranch)
                .Include(t => t.DestinationBranch)
                .Include(t => t.Items)
                .AsQueryable();

            if (currentBranchId.HasValue)
            {
                query = query.Where(t => t.OriginBranchId == currentBranchId.Value || t.DestinationBranchId == currentBranchId.Value);
            }

            if (status.HasValue)
            {
                query = query.Where(t => t.Status == status.Value);
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(t =>
                    t.TransferNumber.Contains(term) ||
                    (t.Notes != null && t.Notes.Contains(term)) ||
                    (t.OriginBranch != null && t.OriginBranch.Name.Contains(term)) ||
                    (t.DestinationBranch != null && t.DestinationBranch.Name.Contains(term)));
            }

            ViewBag.SelectedStatus = status;
            ViewBag.SearchQuery = q;
            ViewBag.CurrentBranchId = currentBranchId;
            return View(await query.OrderByDescending(t => t.Date).Take(100).ToListAsync());
        }

        [Authorize(Policy = Permissions.Transfers.Create)]
        public async Task<IActionResult> Create()
        {
            var branches = await _context.Branches
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .ToListAsync();

            if (branches.Count < 2)
            {
                TempData["Message"] = "Necesitás al menos 2 sucursales activas para realizar una transferencia de stock.";
                return RedirectToAction("Index", "Branches");
            }

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            ViewBag.Branches = branches;
            ViewBag.DefaultOriginBranchId = currentBranchId ?? branches[0].Id;
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> SearchOriginProducts(int branchId, string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return Ok(new List<object>());
            q = q.Trim().ToLower();

            var products = await _context.Products
                .Where(p => p.IsActive && !p.IsDepartment &&
                    (p.Name.ToLower().Contains(q) ||
                     (p.Barcode != null && p.Barcode.Contains(q)) ||
                     p.InternalCode.ToString().Contains(q)))
                .OrderBy(p => p.Name)
                .Take(15)
                .Select(p => new
                {
                    p.Id,
                    p.InternalCode,
                    p.Barcode,
                    p.Name,
                    OriginStock = _context.BranchProducts
                        .Where(bp => bp.BranchId == branchId && bp.ProductId == p.Id)
                        .Select(bp => (decimal?)bp.Stock)
                        .FirstOrDefault() ?? 0m
                })
                .ToListAsync();

            return Ok(products);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Transfers.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int originBranchId, int destinationBranchId, string? notes, string itemsJson, bool dispatchNow = true)
        {
            if (originBranchId == destinationBranchId)
            {
                return Json(new { success = false, message = "La sucursal origen y destino deben ser distintas." });
            }

            var items = JsonSerializer.Deserialize<List<TransferItemInput>>(itemsJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (items == null || !items.Any(i => i.Quantity > 0))
            {
                return Json(new { success = false, message = "Agregá al menos un producto con cantidad mayor a 0." });
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var nextId = (await _context.StockTransfers.MaxAsync(t => (int?)t.Id) ?? 0) + 1;
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

                var transfer = new StockTransfer
                {
                    TransferNumber = $"TR-{DateTime.Now:yyyyMM}-{nextId:D5}",
                    Date = DateTime.Now,
                    OriginBranchId = originBranchId,
                    DestinationBranchId = destinationBranchId,
                    Status = dispatchNow ? StockTransferStatus.InTransit : StockTransferStatus.Draft,
                    CreatedByUserId = userId,
                    Notes = notes
                };

                _context.StockTransfers.Add(transfer);
                await _context.SaveChangesAsync();

                foreach (var item in items.Where(i => i.Quantity > 0))
                {
                    _context.StockTransferItems.Add(new StockTransferItem
                    {
                        StockTransferId = transfer.Id,
                        ProductId = item.ProductId,
                        SentQuantity = item.Quantity
                    });

                    if (dispatchNow)
                    {
                        await _stockService.AdjustStockAsync(
                            originBranchId,
                            item.ProductId,
                            -item.Quantity,
                            MovementType.TransferOut,
                            $"Envío Transferencia {transfer.TransferNumber}",
                            stockTransferId: transfer.Id,
                            saveChanges: false);
                    }
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                return Json(new { success = true, transferId = transfer.Id });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return Json(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> Details(int id)
        {
            var transfer = await _context.StockTransfers
                .Include(t => t.OriginBranch)
                .Include(t => t.DestinationBranch)
                .Include(t => t.CreatedByUser)
                .Include(t => t.ReceivedByUser)
                .Include(t => t.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (transfer == null) return NotFound();
            return View(transfer);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Transfers.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Dispatch(int id)
        {
            var transfer = await _context.StockTransfers
                .Include(t => t.Items)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (transfer == null || transfer.Status != StockTransferStatus.Draft)
                return RedirectToAction(nameof(Details), new { id });

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                foreach (var item in transfer.Items)
                {
                    await _stockService.AdjustStockAsync(
                        transfer.OriginBranchId,
                        item.ProductId,
                        -item.SentQuantity,
                        MovementType.TransferOut,
                        $"Envío Transferencia {transfer.TransferNumber}",
                        stockTransferId: transfer.Id,
                        saveChanges: false);
                }

                transfer.Status = StockTransferStatus.InTransit;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                TempData["Message"] = $"Transferencia {transfer.TransferNumber} despachada. Stock descontado en sucursal origen.";
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Transfers.Receive)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Receive(int id, List<TransferReceiveInput> items)
        {
            var transfer = await _context.StockTransfers
                .Include(t => t.Items)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (transfer == null || transfer.Status != StockTransferStatus.InTransit)
                return RedirectToAction(nameof(Details), new { id });

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var inputMap = (items ?? new List<TransferReceiveInput>()).ToDictionary(x => x.ItemId, x => x.ReceivedQuantity);
                foreach (var item in transfer.Items)
                {
                    decimal qty = inputMap.TryGetValue(item.Id, out var rQty) ? Math.Max(0, rQty) : item.SentQuantity;
                    item.ReceivedQuantity = qty;

                    if (qty > 0)
                    {
                        await _stockService.AdjustStockAsync(
                            transfer.DestinationBranchId,
                            item.ProductId,
                            qty,
                            MovementType.TransferIn,
                            $"Recepción Transferencia {transfer.TransferNumber}",
                            stockTransferId: transfer.Id,
                            saveChanges: false);
                    }
                }

                transfer.Status = StockTransferStatus.Received;
                transfer.ReceivedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                transfer.ReceivedDate = DateTime.Now;

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                TempData["Message"] = $"Transferencia {transfer.TransferNumber} recibida. Stock ingresado en sucursal destino.";
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Transfers.Cancel)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var transfer = await _context.StockTransfers
                .Include(t => t.Items)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (transfer == null || transfer.Status == StockTransferStatus.Received || transfer.Status == StockTransferStatus.Cancelled)
                return RedirectToAction(nameof(Details), new { id });

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                if (transfer.Status == StockTransferStatus.InTransit)
                {
                    foreach (var item in transfer.Items)
                    {
                        await _stockService.AdjustStockAsync(
                            transfer.OriginBranchId,
                            item.ProductId,
                            item.SentQuantity,
                            MovementType.AdjustmentIn,
                            $"Anulación Transferencia {transfer.TransferNumber}",
                            stockTransferId: transfer.Id,
                            saveChanges: false);
                    }
                }

                transfer.Status = StockTransferStatus.Cancelled;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                TempData["Message"] = $"Transferencia {transfer.TransferNumber} anulada.";
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        public async Task<IActionResult> RemitoPdf(int id)
        {
            var transfer = await _context.StockTransfers
                .Include(t => t.OriginBranch)
                .Include(t => t.DestinationBranch)
                .Include(t => t.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (transfer == null) return NotFound();

            var companyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            var companyCuit = _config["CompanyInfo:Cuit"] ?? string.Empty;
            var pdfBytes = _pdfGenerator.GeneratePdf(transfer, companyName, companyCuit);
            return File(pdfBytes, "application/pdf", $"Remito_{transfer.TransferNumber}.pdf");
        }
    }

    public class TransferItemInput
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
    }

    public class TransferReceiveInput
    {
        public int ItemId { get; set; }
        public decimal ReceivedQuantity { get; set; }
    }
}
