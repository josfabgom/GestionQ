using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GestionQ.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public interface ITunnelStateService
    {
        string CurrentUrl { get; }
        string Status { get; } // "starting", "ready", "error"
        string Provider { get; }
        string? LastError { get; }
        Task RestartAsync();
    }

    public class CloudflareTunnelService : IHostedService, ITunnelStateService, IDisposable
    {
        private static readonly Regex TryCloudflareRegex = new(
            @"https://[a-z0-9-]+\.trycloudflare\.com",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private const string OfficialDownloadUrl =
            "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";

        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<CloudflareTunnelService> _logger;
        private readonly object _sync = new();
        private Process? _process;
        private CancellationTokenSource? _loopCts;
        private Task? _monitorTask;

        public string CurrentUrl { get; private set; } = string.Empty;
        public string Status { get; private set; } = "starting";
        public string Provider { get; private set; } = "Cloudflare Quick Tunnel";
        public string? LastError { get; private set; }

        public CloudflareTunnelService(
            IServiceProvider serviceProvider,
            ILogger<CloudflareTunnelService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _loopCts = new CancellationTokenSource();
            _monitorTask = Task.Run(() => RunMonitorLoopAsync(_loopCts.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        public async Task RestartAsync()
        {
            KillCurrentProcess();
            CurrentUrl = string.Empty;
            Status = "starting";
            LastError = null;
            await Task.Delay(300);
        }

        private async Task<(string? Token, string? PublicDomain)> LoadNamedTunnelConfigAsync(CancellationToken ct)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var dict = await db.SystemSettings
                    .AsNoTracking()
                    .Where(s => s.Key == "Cloudflare_TunnelToken" || s.Key == "Cloudflare_PublicDomain")
                    .ToDictionaryAsync(s => s.Key, s => s.Value, ct);

                string? token = dict.GetValueOrDefault("Cloudflare_TunnelToken")?.Trim();
                string? domain = dict.GetValueOrDefault("Cloudflare_PublicDomain")?.Trim();
                return (string.IsNullOrWhiteSpace(token) ? null : token,
                        string.IsNullOrWhiteSpace(domain) ? null : domain);
            }
            catch
            {
                return (null, null);
            }
        }

        private async Task<string?> EnsureBinaryAsync(CancellationToken ct)
        {
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cloudflared.exe");
            if (File.Exists(localPath) && new FileInfo(localPath).Length > 1024 * 1024)
                return localPath;

            string devFallback = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "cloudflared.exe"));
            if (File.Exists(devFallback) && new FileInfo(devFallback).Length > 1024 * 1024)
                return devFallback;

            try
            {
                _logger.LogInformation("[CloudflareTunnel] Descargando cloudflared.exe oficial...");
                Status = "starting";
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("GestionQ/1.0");
                var bytes = await http.GetByteArrayAsync(OfficialDownloadUrl, ct);
                string tmpPath = localPath + ".tmp";
                await File.WriteAllBytesAsync(tmpPath, bytes, ct);
                if (File.Exists(localPath)) File.Delete(localPath);
                File.Move(tmpPath, localPath);
                _logger.LogInformation("[CloudflareTunnel] cloudflared.exe descargado correctamente.");
                return localPath;
            }
            catch (Exception ex)
            {
                LastError = "No se encontró cloudflared.exe y falló la descarga automática: " + ex.Message;
                Status = "error";
                _logger.LogError(ex, "[CloudflareTunnel] Error descargando cloudflared.exe");
                return null;
            }
        }

        private async Task RunMonitorLoopAsync(CancellationToken ct)
        {
            try { await Task.Delay(1200, ct); } catch { return; }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string? exePath = await EnsureBinaryAsync(ct);
                    if (string.IsNullOrEmpty(exePath))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        continue;
                    }

                    var (namedToken, publicDomain) = await LoadNamedTunnelConfigAsync(ct);
                    bool useNamed = !string.IsNullOrWhiteSpace(namedToken);

                    CurrentUrl = string.Empty;
                    Status = "starting";
                    LastError = null;
                    Provider = useNamed ? "Cloudflare Named Tunnel (Fijo)" : "Cloudflare Quick Tunnel";

                    string args = useNamed
                        ? $"tunnel --no-autoupdate --protocol http2 run --token {namedToken}"
                        : "tunnel --url http://127.0.0.1:5144 --no-autoupdate --protocol http2";

                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    proc.OutputDataReceived += (_, e) => HandleOutputLine(e.Data, useNamed, publicDomain);
                    proc.ErrorDataReceived += (_, e) => HandleOutputLine(e.Data, useNamed, publicDomain);

                    lock (_sync)
                    {
                        _process = proc;
                    }

                    if (!proc.Start())
                    {
                        Status = "error";
                        LastError = "No se pudo iniciar el proceso cloudflared.exe.";
                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                        continue;
                    }

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    _logger.LogInformation("[CloudflareTunnel] Proceso iniciado ({Provider}, PID {Pid})", Provider, proc.Id);

                    await proc.WaitForExitAsync(ct);

                    if (!ct.IsCancellationRequested)
                    {
                        _logger.LogWarning("[CloudflareTunnel] cloudflared finalizó (ExitCode={Code}). Reiniciando en 5s...", proc.ExitCode);
                        CurrentUrl = string.Empty;
                        Status = "starting";
                        await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Status = "error";
                    LastError = ex.Message;
                    _logger.LogError(ex, "[CloudflareTunnel] Error en el monitor del túnel");
                    try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch { break; }
                }
            }
        }

        private void HandleOutputLine(string? line, bool useNamed, string? publicDomain)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            if (useNamed)
            {
                if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase))
                {
                    string cleanDomain = (publicDomain ?? string.Empty).Trim().TrimEnd('/');
                    if (!string.IsNullOrWhiteSpace(cleanDomain))
                    {
                        if (!cleanDomain.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                            !cleanDomain.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            cleanDomain = "https://" + cleanDomain;
                        }
                        CurrentUrl = cleanDomain;
                        Status = "ready";
                        LastError = null;
                        _logger.LogInformation("[CloudflareTunnel] Named Tunnel activo en {Url}", CurrentUrl);
                    }
                }
                return;
            }

            var match = TryCloudflareRegex.Match(line);
            if (match.Success)
            {
                string url = match.Value.TrimEnd('/');
                if (!string.Equals(CurrentUrl, url, StringComparison.OrdinalIgnoreCase))
                {
                    CurrentUrl = url;
                    Status = "ready";
                    LastError = null;
                    _logger.LogInformation("[CloudflareTunnel] Quick Tunnel activo en {Url}", url);
                }
            }
        }

        private void KillCurrentProcess()
        {
            lock (_sync)
            {
                try
                {
                    if (_process != null && !_process.HasExited)
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                    _process?.Dispose();
                    _process = null;
                }
                catch { }
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            try { _loopCts?.Cancel(); } catch { }
            KillCurrentProcess();
            if (_monitorTask != null)
            {
                try { await Task.WhenAny(_monitorTask, Task.Delay(2000, cancellationToken)); } catch { }
            }
        }

        public void Dispose()
        {
            try { _loopCts?.Cancel(); } catch { }
            KillCurrentProcess();
            _loopCts?.Dispose();
        }
    }
}
