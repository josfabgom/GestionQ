using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Infrastructure.Services
{
    public interface IStockService
    {
        Task<BranchProduct> GetOrCreateBranchProductAsync(int branchId, int productId);
        Task<StockMovement?> AdjustStockAsync(
            int branchId,
            int productId,
            decimal delta,
            MovementType type,
            string concept,
            int? saleId = null,
            int? purchaseId = null,
            int? stockTransferId = null,
            bool saveChanges = true);
        Task RecalculateConsolidatedStockAsync(int productId, bool saveChanges = true);
        Task EnsureProductInAllBranchesAsync(
            int productId,
            decimal initialPrice,
            decimal initialStock = 0m,
            int? initialStockBranchId = null,
            decimal minimumStock = 0m,
            decimal baseCost = 0m,
            decimal profitMargin = 0m,
            decimal internalTax = 0m);
    }

    public class StockService : IStockService
    {
        private readonly ApplicationDbContext _context;

        public StockService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<BranchProduct> GetOrCreateBranchProductAsync(int branchId, int productId)
        {
            var bp = await _context.BranchProducts
                .FirstOrDefaultAsync(x => x.BranchId == branchId && x.ProductId == productId);

            if (bp != null) return bp;

            var product = await _context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
            bp = new BranchProduct
            {
                BranchId = branchId,
                ProductId = productId,
                Stock = 0m,
                MinimumStock = product?.MinimumStock ?? 0m,
                Price = product?.Price ?? 0m,
                IsActiveInBranch = product?.IsActive ?? true,
                LastModified = DateTime.Now
            };
            _context.BranchProducts.Add(bp);
            return bp;
        }

        public async Task<StockMovement?> AdjustStockAsync(
            int branchId,
            int productId,
            decimal delta,
            MovementType type,
            string concept,
            int? saleId = null,
            int? purchaseId = null,
            int? stockTransferId = null,
            bool saveChanges = true)
        {
            var product = await _context.Products.FindAsync(productId);
            if (product == null || product.IsDepartment)
                return null;

            var bp = await GetOrCreateBranchProductAsync(branchId, productId);
            decimal previousBranchStock = bp.Stock;
            bp.Stock += delta;
            bp.LastModified = DateTime.Now;

            var movement = new StockMovement
            {
                Date = DateTime.Now,
                ProductId = productId,
                BranchId = branchId,
                Quantity = delta,
                Type = type,
                Concept = concept,
                SaleId = saleId,
                PurchaseId = purchaseId,
                StockTransferId = stockTransferId,
                PreviousStock = previousBranchStock,
                NewStock = bp.Stock
            };
            _context.StockMovements.Add(movement);

            // Actualizar stock consolidado en Product.Stock sin disparar log de cambios de producto innecesario
            bool prevIgnore = _context.IgnoreStockChangesForLogging;
            _context.IgnoreStockChangesForLogging = true;
            try
            {
                product.Stock += delta;
                if (saveChanges)
                {
                    await _context.SaveChangesAsync();
                }
            }
            finally
            {
                _context.IgnoreStockChangesForLogging = prevIgnore;
            }

            return movement;
        }

        public async Task RecalculateConsolidatedStockAsync(int productId, bool saveChanges = true)
        {
            var product = await _context.Products.FindAsync(productId);
            if (product == null) return;

            var total = await _context.BranchProducts
                .Where(bp => bp.ProductId == productId)
                .SumAsync(bp => (decimal?)bp.Stock) ?? 0m;

            bool prevIgnore = _context.IgnoreStockChangesForLogging;
            _context.IgnoreStockChangesForLogging = true;
            try
            {
                product.Stock = total;
                if (saveChanges)
                {
                    await _context.SaveChangesAsync();
                }
            }
            finally
            {
                _context.IgnoreStockChangesForLogging = prevIgnore;
            }
        }

        public async Task EnsureProductInAllBranchesAsync(
            int productId,
            decimal initialPrice,
            decimal initialStock = 0m,
            int? initialStockBranchId = null,
            decimal minimumStock = 0m,
            decimal baseCost = 0m,
            decimal profitMargin = 0m,
            decimal internalTax = 0m)
        {
            var branches = await _context.Branches
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .ToListAsync();

            if (branches.Count == 0) return;

            int stockBranchId = initialStockBranchId ?? branches[0].Id;
            var existingBranchIds = new HashSet<int>(
                await _context.BranchProducts
                    .Where(bp => bp.ProductId == productId)
                    .Select(bp => bp.BranchId)
                    .ToListAsync());

            var now = DateTime.Now;
            foreach (var br in branches)
            {
                if (existingBranchIds.Contains(br.Id)) continue;

                _context.BranchProducts.Add(new BranchProduct
                {
                    BranchId = br.Id,
                    ProductId = productId,
                    Stock = br.Id == stockBranchId ? initialStock : 0m,
                    MinimumStock = minimumStock,
                    BaseCost = baseCost,
                    ProfitMargin = profitMargin,
                    InternalTax = internalTax,
                    Price = initialPrice,
                    NeedsLabelPrint = initialPrice > 0,
                    IsActiveInBranch = true,
                    LastModified = now
                });
            }

            await _context.SaveChangesAsync();
        }
    }
}
