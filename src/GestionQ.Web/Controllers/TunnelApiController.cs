using System;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/tunnel")]
    public class TunnelApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ITunnelStateService _tunnelState;

        public TunnelApiController(ApplicationDbContext context, ITunnelStateService tunnelState)
        {
            _context = context;
            _tunnelState = tunnelState;
        }

        private async Task<string> GetOrCreateScannerTokenAsync()
        {
            var setting = await _context.SystemSettings
                .FirstOrDefaultAsync(s => s.Key == "MobileScanner_Token");

            if (setting == null || string.IsNullOrWhiteSpace(setting.Value))
            {
                string newToken = GenerateShortToken();
                if (setting == null)
                {
                    setting = new SystemSetting
                    {
                        Key = "MobileScanner_Token",
                        Value = newToken,
                        Description = "Token de seguridad para vincular el Escáner Móvil"
                    };
                    _context.SystemSettings.Add(setting);
                }
                else
                {
                    setting.Value = newToken;
                }
                await _context.SaveChangesAsync();
                return newToken;
            }

            return setting.Value.Trim();
        }

        private static string GenerateShortToken()
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            Span<byte> bytes = stackalloc byte[8];
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            char[] result = new char[8];
            for (int i = 0; i < 8; i++)
            {
                result[i] = chars[bytes[i] % chars.Length];
            }
            return new string(result);
        }

        [HttpGet("url")]
        public async Task<IActionResult> GetUrl()
        {
            string token = await GetOrCreateScannerTokenAsync();
            return Ok(new
            {
                url = _tunnelState.CurrentUrl,
                status = _tunnelState.Status, // "starting", "ready", "error"
                provider = _tunnelState.Provider,
                error = _tunnelState.LastError,
                token
            });
        }

        [HttpPost("restart")]
        public async Task<IActionResult> RestartTunnel()
        {
            await _tunnelState.RestartAsync();
            string token = await GetOrCreateScannerTokenAsync();
            return Ok(new
            {
                success = true,
                url = _tunnelState.CurrentUrl,
                status = _tunnelState.Status,
                provider = _tunnelState.Provider,
                token
            });
        }

        [HttpPost("regenerate-token")]
        public async Task<IActionResult> RegenerateToken()
        {
            string newToken = GenerateShortToken();
            var setting = await _context.SystemSettings
                .FirstOrDefaultAsync(s => s.Key == "MobileScanner_Token");

            if (setting == null)
            {
                _context.SystemSettings.Add(new SystemSetting
                {
                    Key = "MobileScanner_Token",
                    Value = newToken,
                    Description = "Token de seguridad para vincular el Escáner Móvil"
                });
            }
            else
            {
                setting.Value = newToken;
            }

            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true,
                token = newToken,
                url = _tunnelState.CurrentUrl,
                status = _tunnelState.Status,
                provider = _tunnelState.Provider
            });
        }
    }
}
