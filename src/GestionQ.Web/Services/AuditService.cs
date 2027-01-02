using System;
using System.Security.Claims;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.Http;

namespace GestionQ.Web.Services
{
    public interface IAuditService
    {
        Task LogAsync(
            string module,
            string action,
            string summary,
            string? entityName = null,
            string? entityId = null,
            string? details = null,
            string severity = "Info",
            int? branchId = null);
    }

    public class AuditService : IAuditService
    {
        private readonly ApplicationDbContext _context;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public AuditService(ApplicationDbContext context, IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task LogAsync(
            string module,
            string action,
            string summary,
            string? entityName = null,
            string? entityId = null,
            string? details = null,
            string severity = "Info",
            int? branchId = null)
        {
            try
            {
                var http = _httpContextAccessor.HttpContext;
                string? userId = http?.User?.FindFirstValue(ClaimTypes.NameIdentifier);
                string userName = http?.User?.Identity?.Name ?? "Sistema";
                string? ip = http?.Connection?.RemoteIpAddress?.ToString();

                _context.AuditLogs.Add(new AuditLog
                {
                    Timestamp = DateTime.Now,
                    UserId = userId,
                    UserName = userName,
                    Module = module,
                    Action = action,
                    EntityName = entityName,
                    EntityId = entityId,
                    Summary = summary.Length > 400 ? summary.Substring(0, 400) : summary,
                    Details = details,
                    BranchId = branchId,
                    IpAddress = ip,
                    Severity = severity
                });

                await _context.SaveChangesAsync();
            }
            catch
            {
                // No interrumpir flujo operativo si falla auditoría
            }
        }
    }
}
