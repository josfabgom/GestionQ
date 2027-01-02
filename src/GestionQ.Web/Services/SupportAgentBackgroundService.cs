using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public interface ISupportIncidentQueue
    {
        void Enqueue(SupportReportEnvelope envelope);
        ChannelReader<SupportReportEnvelope> Reader { get; }
    }

    public class SupportIncidentQueue : ISupportIncidentQueue
    {
        private readonly Channel<SupportReportEnvelope> _channel = Channel.CreateBounded<SupportReportEnvelope>(
            new BoundedChannelOptions(200)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

        public ChannelReader<SupportReportEnvelope> Reader => _channel.Reader;

        public void Enqueue(SupportReportEnvelope envelope)
        {
            if (envelope == null) return;
            _channel.Writer.TryWrite(envelope);
        }
    }

    public class SupportAgentBackgroundService : BackgroundService
    {
        private readonly ISupportIncidentQueue _queue;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ISupportClientIdentityProvider _identityProvider;
        private readonly ILogger<SupportAgentBackgroundService> _logger;

        public SupportAgentBackgroundService(
            ISupportIncidentQueue queue,
            IServiceScopeFactory scopeFactory,
            ISupportClientIdentityProvider identityProvider,
            ILogger<SupportAgentBackgroundService> logger)
        {
            _queue = queue;
            _scopeFactory = scopeFactory;
            _identityProvider = identityProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var queueTask = ProcessQueueAsync(stoppingToken);
            var digestTask = RunDailyDigestLoopAsync(stoppingToken);
            await Task.WhenAll(queueTask, digestTask);
        }

        private async Task ProcessQueueAsync(CancellationToken ct)
        {
            await foreach (var envelope in _queue.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await HandleEnvelopeAsync(envelope, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error en SupportAgentBackgroundService al procesar incidente.");
                }
            }
        }

        private async Task HandleEnvelopeAsync(SupportReportEnvelope env, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settingsSvc = scope.ServiceProvider.GetRequiredService<ISupportSettingsService>();
            var gemini = scope.ServiceProvider.GetRequiredService<ISupportGeminiTriageService>();
            var wp = scope.ServiceProvider.GetRequiredService<ISupportWhatsAppNotifier>();

            var settings = await settingsSvc.GetSettingsAsync();
            if (!settings.Enabled && !env.ForceNotify) return;

            bool isAutomatic = env.Type is "AutoError" or "BackgroundError";
            if (isAutomatic && !settings.AutoCaptureErrors && !env.ForceNotify) return;

            string? sanitizedError = SupportDataSanitizer.Sanitize(env.RawError, 4000);
            string? sanitizedMessage = SupportDataSanitizer.Sanitize(env.UserMessage, 2000);

            string fingerprint = SupportDataSanitizer.ComputeFingerprint(
                env.Type,
                env.Module,
                env.RouteUrl,
                isAutomatic ? (sanitizedError ?? env.Title) : $"{env.Title}|{Guid.NewGuid():N}");

            // Deduplicación solo para errores automáticos / en segundo plano
            if (isAutomatic)
            {
                var windowCutoff = DateTime.Now.AddMinutes(-settings.DedupeWindowMinutes);
                var existing = await db.SupportIncidents
                    .Where(i => i.FingerprintHash == fingerprint && i.LastOccurredAt >= windowCutoff && i.Status != "Resolved" && i.Status != "Ignored")
                    .OrderByDescending(i => i.LastOccurredAt)
                    .FirstOrDefaultAsync(ct);

                if (existing != null)
                {
                    existing.OccurrenceCount++;
                    existing.LastOccurredAt = env.OccurredAt;
                    await db.SaveChangesAsync(ct);
                    return;
                }
            }

            var identity = await _identityProvider.GetIdentityAsync(db, ct);

            var incident = new SupportIncident
            {
                Type = env.Type,
                Severity = SupportDataSanitizer.NormalizeSeverity(env.SuggestedSeverity),
                Module = string.IsNullOrWhiteSpace(env.Module) ? "Sistema" : env.Module.Trim(),
                Status = "New",
                ClientName = identity.ClientDisplayName,
                ClientPhone = identity.ClientPhone,
                ServerPcName = identity.ServerPcSummary,
                ClientPcInfo = string.IsNullOrWhiteSpace(env.ClientPcInfo) ? $"{identity.ServerPcName} (Servidor)" : env.ClientPcInfo,
                HardwareId = identity.HardwareId,
                BranchName = env.BranchName,
                UserName = env.UserName,
                RouteUrl = env.RouteUrl,
                AppVersion = identity.AppVersion,
                Title = string.IsNullOrWhiteSpace(env.Title) ? "Incidente detectado" : (env.Title.Length > 200 ? env.Title[..200] : env.Title),
                UserMessage = sanitizedMessage,
                RawError = sanitizedError,
                ScreenshotPath = env.ScreenshotPath,
                FingerprintHash = fingerprint,
                OccurrenceCount = 1,
                CreatedAt = env.OccurredAt,
                LastOccurredAt = env.OccurredAt,
                NotificationStatus = "Pending"
            };

            // Análisis con Gemini (con fallback local automático)
            var triage = await gemini.AnalyzeAsync(incident, settings, ct);
            incident.AiAnalyzed = triage.AnalyzedByAi;
            incident.AiModelUsed = triage.ModelUsed;
            incident.Severity = triage.Severity;
            if (!string.IsNullOrWhiteSpace(triage.Module)) incident.Module = triage.Module;
            if (!string.IsNullOrWhiteSpace(triage.Title)) incident.Title = triage.Title;
            incident.AiSummary = triage.Summary;
            incident.AiProbableCause = triage.ProbableCause;
            incident.AiSuggestedAction = triage.SuggestedAction;

            db.SupportIncidents.Add(incident);
            await db.SaveChangesAsync(ct);

            // Decidir si notificar por WhatsApp
            bool isClientSubmitted = env.Type is "ClientError" or "ClientRequest" or "FeatureRequest";
            bool meetsThreshold = SupportDataSanitizer.SeverityRank(incident.Severity) >= SupportDataSanitizer.SeverityRank(settings.MinSeverityNotify);

            if (!settings.IsWhatsAppConfigured)
            {
                incident.NotificationStatus = "Skipped";
                incident.NotificationError = "WhatsApp aún no configurado.";
            }
            else if (env.ForceNotify || isClientSubmitted || meetsThreshold)
            {
                var sendResult = await wp.SendIncidentAsync(incident, settings, ct);
                incident.NotificationChannel = sendResult.Channel;
                incident.NotificationStatus = sendResult.Success ? "Sent" : "Failed";
                incident.NotifiedAt = sendResult.Success ? DateTime.Now : null;
                incident.NotificationError = sendResult.ErrorMessage;
            }
            else
            {
                incident.NotificationStatus = "Skipped";
                incident.NotificationError = $"Severidad {incident.Severity} por debajo del umbral ({settings.MinSeverityNotify}).";
            }

            await db.SaveChangesAsync(ct);
        }

        private async Task RunDailyDigestLoopAsync(CancellationToken ct)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(2), ct); }
            catch (OperationCanceledException) { return; }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await CheckAndSendDailyDigestAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error en ciclo de resumen diario de soporte.");
                }

                try { await Task.Delay(TimeSpan.FromMinutes(15), ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task CheckAndSendDailyDigestAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var settingsSvc = scope.ServiceProvider.GetRequiredService<ISupportSettingsService>();
            var settings = await settingsSvc.GetSettingsAsync();

            if (!settings.Enabled || !settings.DailyDigestEnabled || !settings.IsWhatsAppConfigured)
                return;

            var now = DateTime.Now;
            string todayIso = now.ToString("yyyy-MM-dd");
            if (now.Hour < settings.DailyDigestHour || settings.LastDailyDigestDate == todayIso)
                return;

            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var wp = scope.ServiceProvider.GetRequiredService<ISupportWhatsAppNotifier>();

            var since = now.Date;
            var todayIncidents = await db.SupportIncidents
                .AsNoTracking()
                .Where(i => i.LastOccurredAt >= since)
                .ToListAsync(ct);

            var identity = await _identityProvider.GetIdentityAsync(db, ct);

            string backupStatus = await db.SystemSettings.AsNoTracking()
                .Where(s => s.Key == "Backup_LastStatus")
                .Select(s => s.Value)
                .FirstOrDefaultAsync(ct) ?? "Sin registros";

            int pendingArca = await db.Sales.AsNoTracking()
                .CountAsync(s => s.RequestElectronicInvoice && !s.IsCancelled && s.Date >= now.AddDays(-5)
                    && (s.ElectronicInvoice == null || s.ElectronicInvoice.Status == "Pending" || s.ElectronicInvoice.Status == "PendingRetry"), ct);

            int crit = todayIncidents.Count(i => i.Severity == "Critical");
            int high = todayIncidents.Count(i => i.Severity == "High");
            int clientReqs = todayIncidents.Count(i => i.Type is "ClientRequest" or "FeatureRequest" or "ClientError");

            var sb = new StringBuilder();
            sb.AppendLine($"📊 *RESUMEN DIARIO — {identity.ClientDisplayName}*");
            if (!string.IsNullOrWhiteSpace(identity.ClientPhone))
                sb.AppendLine($"📞 Tel. Cliente: {identity.ClientPhone}");
            sb.AppendLine($"💻 PC Servidor: {identity.ServerPcSummary}");
            sb.AppendLine($"🔑 HWID: {identity.HardwareId} · v{identity.AppVersion}");
            sb.AppendLine($"📅 Fecha: {now:dd/MM/yyyy HH:mm}");
            sb.AppendLine();
            sb.AppendLine($"• Incidentes hoy: *{todayIncidents.Count}* (🚨 Críticos: {crit} | 🔴 Altos: {high})");
            sb.AppendLine($"• Pedidos del cliente hoy: *{clientReqs}*");
            sb.AppendLine($"• Facturas ARCA pendientes: *{pendingArca}*");
            sb.AppendLine($"• Último Backup SQL: {backupStatus}");

            if (todayIncidents.Any())
            {
                sb.AppendLine();
                sb.AppendLine("*Destacados:*");
                foreach (var inc in todayIncidents.OrderByDescending(i => SupportDataSanitizer.SeverityRank(i.Severity)).Take(4))
                {
                    sb.AppendLine($"- [{inc.Severity}] {inc.Module}: {inc.Title} (x{inc.OccurrenceCount})");
                }
            }

            var res = await wp.SendRawMessageAsync(sb.ToString(), settings, null, ct);
            if (res.Success)
            {
                await settingsSvc.MarkDailyDigestSentAsync(todayIso);
            }
        }
    }
}
