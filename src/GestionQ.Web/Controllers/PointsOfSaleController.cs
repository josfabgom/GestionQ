using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;

using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class PointsOfSaleController : Controller
    {
        private readonly ApplicationDbContext _context;

        public PointsOfSaleController(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index()
        {
            var list = await _context.PointsOfSale
                .Include(p => p.Branch)
                .OrderBy(p => p.BranchId)
                .ThenBy(p => p.PosNumber)
                .ToListAsync();
            return View(list);
        }
        [Authorize(Policy = Permissions.Config.Create)]

        public async Task<IActionResult> Create(int? branchId = null)
        {
            ViewBag.Branches = await _context.Branches.Where(b => b.IsActive).OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Name).ToListAsync();
            var model = new PointOfSale
            {
                BranchId = branchId ?? await _context.Branches.Where(b => b.IsMainBranch).Select(b => (int?)b.Id).FirstOrDefaultAsync(),
                IsActive = true,
                SyncOnlyWithStock = true,
                SyncCustomers = true
            };
            return View(model);
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Config.Create)]
        public async Task<IActionResult> Create(PointOfSale model)
        {
            if (ModelState.IsValid)
            {
                if (!model.BranchId.HasValue)
                {
                    model.BranchId = await _context.Branches.OrderByDescending(b => b.IsMainBranch).Select(b => (int?)b.Id).FirstOrDefaultAsync();
                }
                _context.PointsOfSale.Add(model);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            ViewBag.Branches = await _context.Branches.Where(b => b.IsActive).OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Name).ToListAsync();
            return View(model);
        }
        [Authorize(Policy = Permissions.Config.Edit)]

        public async Task<IActionResult> Edit(int id)
        {
            var pos = await _context.PointsOfSale.FindAsync(id);
            if (pos == null) return NotFound();
            ViewBag.Branches = await _context.Branches.Where(b => b.IsActive).OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Name).ToListAsync();
            return View(pos);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        public async Task<IActionResult> Edit(PointOfSale model)
        {
            if (ModelState.IsValid)
            {
                var existing = await _context.PointsOfSale.FindAsync(model.Id);
                if (existing == null) return NotFound();

                existing.Name = model.Name;
                existing.PosNumber = model.PosNumber;
                existing.BranchId = model.BranchId;
                existing.MachineName = model.MachineName;
                existing.PosIdentifier = model.PosIdentifier;
                existing.ApiToken = model.ApiToken;
                existing.SyncOnlyWithStock = model.SyncOnlyWithStock;
                existing.SyncCustomers = model.SyncCustomers;
                existing.Description = model.Description;
                existing.PrinterName = model.PrinterName;
                existing.PrintCopies = model.PrintCopies;
                existing.IsActive = model.IsActive;

                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            ViewBag.Branches = await _context.Branches.Where(b => b.IsActive).OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Name).ToListAsync();
            return View(model);
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Config.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var pos = await _context.PointsOfSale.FindAsync(id);
            if (pos != null)
            {
                pos.IsActive = false;
                _context.PointsOfSale.Update(pos);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
