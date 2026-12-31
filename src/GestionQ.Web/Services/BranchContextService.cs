using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    public interface IBranchContextService
    {
        Task<List<Branch>> GetAccessibleBranchesAsync();
        Task<bool> CanViewAllBranchesAsync();
        Task<int?> GetCurrentBranchIdAsync();
        Task<Branch?> GetCurrentBranchAsync();
        Task<int> GetEffectiveWriteBranchIdAsync(int? requestedBranchId = null);
        Task<bool> CanAccessBranchAsync(int branchId);
        void SetCurrentBranchCookie(int? branchId);
    }

    public class BranchContextService : IBranchContextService
    {
        public const string CookieName = "GestionQ_ActiveBranchId";

        private readonly ApplicationDbContext _context;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public BranchContextService(ApplicationDbContext context, IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _httpContextAccessor = httpContextAccessor;
        }

        private ClaimsPrincipal? CurrentUser => _httpContextAccessor.HttpContext?.User;

        public async Task<bool> CanViewAllBranchesAsync()
        {
            var user = CurrentUser;
            if (user == null || user.Identity?.IsAuthenticated != true)
                return false;

            if (user.IsInRole("Admin") || user.HasClaim("Permission", Permissions.Branches.ViewAll))
                return true;

            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return false;

            // Retrocompatibilidad: si un usuario no tiene restricciones explícitas en UserBranches, puede ver todas
            var hasRestrictions = await _context.UserBranches.AnyAsync(ub => ub.UserId == userId);
            return !hasRestrictions;
        }

        public async Task<List<Branch>> GetAccessibleBranchesAsync()
        {
            var allActive = await _context.Branches
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .ToListAsync();

            if (await CanViewAllBranchesAsync())
                return allActive;

            var userId = CurrentUser?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return new List<Branch>();

            var assignedIds = await _context.UserBranches
                .AsNoTracking()
                .Where(ub => ub.UserId == userId)
                .Select(ub => ub.BranchId)
                .ToListAsync();

            var filtered = allActive.Where(b => assignedIds.Contains(b.Id)).ToList();
            return filtered.Count > 0 ? filtered : allActive;
        }

        public async Task<bool> CanAccessBranchAsync(int branchId)
        {
            var accessible = await GetAccessibleBranchesAsync();
            return accessible.Any(b => b.Id == branchId);
        }

        public async Task<int?> GetCurrentBranchIdAsync()
        {
            var accessible = await GetAccessibleBranchesAsync();
            if (accessible.Count == 0)
                return null;

            bool canViewAll = await CanViewAllBranchesAsync();
            var cookieValue = _httpContextAccessor.HttpContext?.Request.Cookies[CookieName];

            if (string.Equals(cookieValue, "all", StringComparison.OrdinalIgnoreCase))
            {
                return canViewAll ? null : accessible[0].Id;
            }

            if (int.TryParse(cookieValue, out int parsedId) && accessible.Any(b => b.Id == parsedId))
            {
                return parsedId;
            }

            // Si puede ver todas y no eligió una puntual, por defecto entra en Vista Global (null)
            // excepto si solo existe una sucursal o el usuario está limitado a una sucursal
            if (canViewAll)
            {
                return null;
            }

            var userId = CurrentUser?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(userId))
            {
                var defaultBranchId = await _context.UserBranches
                    .AsNoTracking()
                    .Where(ub => ub.UserId == userId && ub.IsDefault)
                    .Select(ub => (int?)ub.BranchId)
                    .FirstOrDefaultAsync();

                if (defaultBranchId.HasValue && accessible.Any(b => b.Id == defaultBranchId.Value))
                    return defaultBranchId.Value;
            }

            return accessible[0].Id;
        }

        public async Task<Branch?> GetCurrentBranchAsync()
        {
            var currentId = await GetCurrentBranchIdAsync();
            if (!currentId.HasValue) return null;

            return await _context.Branches
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == currentId.Value);
        }

        public async Task<int> GetEffectiveWriteBranchIdAsync(int? requestedBranchId = null)
        {
            var accessible = await GetAccessibleBranchesAsync();

            if (requestedBranchId.HasValue && accessible.Any(b => b.Id == requestedBranchId.Value))
                return requestedBranchId.Value;

            var currentId = await GetCurrentBranchIdAsync();
            if (currentId.HasValue && accessible.Any(b => b.Id == currentId.Value))
                return currentId.Value;

            var main = accessible.FirstOrDefault(b => b.IsMainBranch) ?? accessible.FirstOrDefault();
            if (main != null)
                return main.Id;

            var anyBranch = await _context.Branches.OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Id).FirstOrDefaultAsync();
            return anyBranch?.Id ?? 1;
        }

        public void SetCurrentBranchCookie(int? branchId)
        {
            var response = _httpContextAccessor.HttpContext?.Response;
            if (response == null) return;

            response.Cookies.Append(
                CookieName,
                branchId.HasValue ? branchId.Value.ToString() : "all",
                new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddDays(30),
                    HttpOnly = false,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax
                });
        }
    }
}
