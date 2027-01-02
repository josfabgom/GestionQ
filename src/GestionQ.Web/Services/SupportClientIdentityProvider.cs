using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GestionQ.Infrastructure.Data;
using GestionQ.Licensing;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Services
{
    public class SupportClientIdentity
    {
        public string ClientDisplayName { get; set; } = string.Empty;
        public string? ClientPhone { get; set; }
        public string? Cuit { get; set; }
        public string ServerPcName { get; set; } = string.Empty;
        public string? ServerLocalIp { get; set; }
        public string HardwareId { get; set; } = string.Empty;
        public string AppVersion { get; set; } = "1.0.0";

        public string ServerPcSummary =>
            string.IsNullOrWhiteSpace(ServerLocalIp)
                ? ServerPcName
                : $"{ServerPcName} ({ServerLocalIp})";
    }

    public interface ISupportClientIdentityProvider
    {
        Task<SupportClientIdentity> GetIdentityAsync(ApplicationDbContext db, CancellationToken ct = default);
        string ResolveOriginPc(HttpContext? httpContext);
    }

    public class SupportClientIdentityProvider : ISupportClientIdentityProvider
    {
        private readonly IConfiguration _config;
        private readonly string _hardwareId;
        private readonly string _appVersion;

        public SupportClientIdentityProvider(IConfiguration config)
        {
            _config = config;
            _hardwareId = ResolveHardwareIdSafe();
            _appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        }

        public async Task<SupportClientIdentity> GetIdentityAsync(ApplicationDbContext db, CancellationToken ct = default)
        {
            string? fantasy = _config["CompanyInfo:FantasyName"]?.Trim();
            string? legalName = _config["CompanyInfo:Name"]?.Trim();
            string? phone = _config["CompanyInfo:Phone"]?.Trim();
            string? cuit = _config["CompanyInfo:Cuit"]?.Trim();
            string? licenseClient = TryGetLicenseClientName();

            if (string.IsNullOrWhiteSpace(cuit))
            {
                cuit = await db.SystemSettings.AsNoTracking()
                    .Where(s => s.Key == "Afip_Cuit")
                    .Select(s => s.Value)
                    .FirstOrDefaultAsync(ct);
            }

            // Construir nombre claro del cliente priorizando Fantasía + Razón Social / Licencia
            string primary = !string.IsNullOrWhiteSpace(fantasy) ? fantasy
                : (!string.IsNullOrWhiteSpace(licenseClient) ? licenseClient
                : (!string.IsNullOrWhiteSpace(legalName) ? legalName : Environment.MachineName));

            string? secondary = null;
            if (!string.IsNullOrWhiteSpace(legalName) && !string.Equals(legalName, primary, StringComparison.OrdinalIgnoreCase))
                secondary = legalName;
            else if (!string.IsNullOrWhiteSpace(licenseClient) && !string.Equals(licenseClient, primary, StringComparison.OrdinalIgnoreCase))
                secondary = licenseClient;

            string display = secondary != null ? $"{primary} ({secondary})" : primary;
            if (!string.IsNullOrWhiteSpace(cuit))
                display += $" · CUIT {cuit}";

            if (display.Length > 120) display = display[..117] + "...";

            return new SupportClientIdentity
            {
                ClientDisplayName = display,
                ClientPhone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                Cuit = cuit,
                ServerPcName = Environment.MachineName,
                ServerLocalIp = ResolveLocalLanIp(),
                HardwareId = _hardwareId,
                AppVersion = _appVersion
            };
        }

        public string ResolveOriginPc(HttpContext? httpContext)
        {
            if (httpContext == null)
                return $"{Environment.MachineName} (Proceso Servidor)";

            string? forwarded = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            string ip = !string.IsNullOrWhiteSpace(forwarded)
                ? forwarded.Split(',')[0].Trim()
                : (httpContext.Connection.RemoteIpAddress?.ToString() ?? "desconocida");

            if (ip == "::1" || ip == "127.0.0.1")
                ip = $"Local ({Environment.MachineName})";
            else if (ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
                ip = ip[7..];

            string ua = httpContext.Request.Headers["User-Agent"].FirstOrDefault() ?? string.Empty;
            string device = SummarizeUserAgent(ua);

            // Si tiene cookie de terminal POS, incluirla
            string? posTerminal = httpContext.Request.Cookies["PosTerminalName"] ?? httpContext.Request.Cookies["GestionQ_Terminal"];
            string result = !string.IsNullOrWhiteSpace(posTerminal)
                ? $"{posTerminal} · IP {ip} ({device})"
                : $"IP {ip} ({device})";

            return result.Length > 160 ? result[..157] + "..." : result;
        }

        private string? TryGetLicenseClientName()
        {
            try
            {
                string? licKey = _config["LicenseKey"];
                if (string.IsNullOrWhiteSpace(licKey)) return null;
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(licKey));
                var lic = LicenseModel.FromJson(json);
                return string.IsNullOrWhiteSpace(lic?.ClientName) ? null : lic.ClientName.Trim();
            }
            catch
            {
                return null;
            }
        }

        private static string? ResolveLocalLanIp()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                var ip = host.AddressList.FirstOrDefault(a =>
                    a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                return ip?.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static string SummarizeUserAgent(string ua)
        {
            if (string.IsNullOrWhiteSpace(ua)) return "Navegador";
            string os = ua.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
                : ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iOS"
                : ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
                : ua.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux"
                : "Equipo";

            string browser = ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge"
                : ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ? "Chrome"
                : ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ? "Firefox"
                : ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "Safari"
                : "App";

            return $"{os} / {browser}";
        }

        private static string ResolveHardwareIdSafe()
        {
            try { return HardwareInfo.GetHardwareId(); }
            catch { return Environment.MachineName; }
        }
    }
}
