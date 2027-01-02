using System;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/tunnel")]
    public class TunnelApiController : ControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly ApplicationDbContext _context;

        public TunnelApiController(IConfiguration configuration, ApplicationDbContext context)
        {
            _configuration = configuration;
            _context = context;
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
            // Código legible de 8 caracteres sin caracteres ambiguos (O/0, I/1)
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
            var domain = _configuration["Ngrok:Domain"];
            if (string.IsNullOrWhiteSpace(domain))
            {
                return Ok(new { url = "", status = "waiting", token });
            }

            return Ok(new { url = $"https://{domain}", status = "ready", token });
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
            var domain = _configuration["Ngrok:Domain"];
            string url = string.IsNullOrWhiteSpace(domain) ? "" : $"https://{domain}";

            return Ok(new { success = true, token = newToken, url, status = string.IsNullOrWhiteSpace(url) ? "waiting" : "ready" });
        }
    }
}
