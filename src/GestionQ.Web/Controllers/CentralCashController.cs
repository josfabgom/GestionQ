using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Roles = "Admin")]
    public class CentralCashController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IBranchContextService _branchContext;

        public CentralCashController(
            ApplicationDbContext context,
            UserManager<IdentityUser> userManager,
            IBranchContextService branchContext)
        {
            _context = context;
            _userManager = userManager;
            _branchContext = branchContext;
        }

        public async Task<IActionResult> Index(DateTime? startDate, DateTime? endDate)
        {
            var currentBranch = await _branchContext.GetCurrentBranchAsync();
            var accessibleBranches = await _branchContext.GetAccessibleBranchesAsync();
            var accessibleIds = accessibleBranches.Select(b => b.Id).ToList();

            var query = _context.CentralCashMovements
                .Include(m => m.User)
                .Include(m => m.Branch)
                .AsQueryable();

            if (currentBranch != null)
            {
                query = query.Where(m => m.BranchId == currentBranch.Id);
            }
            else if (accessibleIds.Count > 0)
            {
                query = query.Where(m => m.BranchId == null || accessibleIds.Contains(m.BranchId.Value));
            }

            if (startDate.HasValue)
                query = query.Where(m => m.Date.Date >= startDate.Value.Date);
            if (endDate.HasValue)
                query = query.Where(m => m.Date.Date <= endDate.Value.Date);

            var movements = await query.OrderByDescending(m => m.Date).Take(300).ToListAsync();

            // Saldo por sucursal + saldo global consolidado
            var rawBranchBalances = await _context.CentralCashMovements
                .Where(m => m.BranchId != null && accessibleIds.Contains(m.BranchId.Value))
                .GroupBy(m => new { BranchId = m.BranchId!.Value, m.Type })
                .Select(g => new { g.Key.BranchId, g.Key.Type, Total = g.Sum(x => x.Amount) })
                .ToListAsync();

            var branchBalances = new List<(Branch Branch, decimal Balance)>();
            decimal globalBalance = 0m;
            foreach (var br in accessibleBranches)
            {
                decimal ing = rawBranchBalances.Where(x => x.BranchId == br.Id && x.Type == "Ingreso").Sum(x => x.Total);
                decimal egr = rawBranchBalances.Where(x => x.BranchId == br.Id && x.Type == "Egreso").Sum(x => x.Total);
                decimal bal = ing - egr;
                branchBalances.Add((br, bal));
                globalBalance += bal;
            }

            decimal currentBalance = currentBranch != null
                ? branchBalances.FirstOrDefault(x => x.Branch.Id == currentBranch.Id).Balance
                : globalBalance;

            ViewBag.CurrentBranch = currentBranch;
            ViewBag.Branches = accessibleBranches;
            ViewBag.BranchBalances = branchBalances;
            ViewBag.GlobalBalance = globalBalance;
            ViewBag.CurrentBalance = currentBalance;
            ViewBag.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.StartDate = startDate;
            ViewBag.EndDate = endDate;

            return View(movements);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateMovement(CentralCashMovement model)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound();

            if (ModelState.IsValid)
            {
                model.UserId = user.Id;
                model.Date = DateTime.Now;
                model.BranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(model.BranchId);
                _context.CentralCashMovements.Add(model);
                await _context.SaveChangesAsync();
                TempData["Message"] = "Movimiento registrado exitosamente.";
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TransferCash(int originBranchId, int destinationBranchId, decimal amount, string? concept)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound();

            if (originBranchId == destinationBranchId || amount <= 0)
            {
                TempData["Message"] = "Verificá las sucursales y que el monto sea mayor a $0.";
                return RedirectToAction(nameof(Index));
            }

            var origin = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == originBranchId);
            var dest = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == destinationBranchId);
            if (origin == null || dest == null) return NotFound();

            var now = DateTime.Now;
            string note = string.IsNullOrWhiteSpace(concept) ? "" : $" - {concept.Trim()}";

            _context.CentralCashMovements.Add(new CentralCashMovement
            {
                Date = now,
                Type = "Egreso",
                Amount = amount,
                Concept = $"Transferencia de efectivo hacia {dest.Code} ({dest.Name}){note}",
                UserId = user.Id,
                BranchId = originBranchId
            });

            _context.CentralCashMovements.Add(new CentralCashMovement
            {
                Date = now,
                Type = "Ingreso",
                Amount = amount,
                Concept = $"Recepción de efectivo desde {origin.Code} ({origin.Name}){note}",
                UserId = user.Id,
                BranchId = destinationBranchId
            });

            await _context.SaveChangesAsync();
            TempData["Message"] = $"Transferencia de {amount:C2} registrada de {origin.Name} hacia {dest.Name}.";
            return RedirectToAction(nameof(Index));
        }
    }
}
