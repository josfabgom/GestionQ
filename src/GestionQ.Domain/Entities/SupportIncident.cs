using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class SupportIncident
    {
        public int Id { get; set; }

        /// <summary>AutoError | BackgroundError | ClientError | ClientRequest | FeatureRequest</summary>
        [Required, StringLength(30)]
        public string Type { get; set; } = "AutoError";

        /// <summary>Critical | High | Medium | Low</summary>
        [Required, StringLength(20)]
        public string Severity { get; set; } = "Medium";

        [Required, StringLength(60)]
        public string Module { get; set; } = "Sistema";

        /// <summary>New | InProgress | Resolved | Ignored</summary>
        [Required, StringLength(20)]
        public string Status { get; set; } = "New";

        [StringLength(120)]
        public string? ClientName { get; set; }

        [StringLength(50)]
        public string? ClientPhone { get; set; }

        [StringLength(100)]
        public string? ServerPcName { get; set; }

        [StringLength(160)]
        public string? ClientPcInfo { get; set; }

        [StringLength(64)]
        public string? HardwareId { get; set; }

        [StringLength(80)]
        public string? BranchName { get; set; }

        [StringLength(80)]
        public string? UserName { get; set; }

        [StringLength(300)]
        public string? RouteUrl { get; set; }

        [StringLength(40)]
        public string? AppVersion { get; set; }

        [Required, StringLength(200)]
        public string Title { get; set; } = string.Empty;

        [StringLength(2000)]
        public string? UserMessage { get; set; }

        public string? RawError { get; set; }

        [StringLength(260)]
        public string? ScreenshotPath { get; set; }

        // Análisis IA (Gemini)
        public bool AiAnalyzed { get; set; } = false;

        [StringLength(60)]
        public string? AiModelUsed { get; set; }

        [StringLength(500)]
        public string? AiSummary { get; set; }

        [StringLength(600)]
        public string? AiProbableCause { get; set; }

        [StringLength(800)]
        public string? AiSuggestedAction { get; set; }

        // Deduplicación y seguimiento
        [Required, StringLength(64)]
        public string FingerprintHash { get; set; } = string.Empty;

        public int OccurrenceCount { get; set; } = 1;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime LastOccurredAt { get; set; } = DateTime.Now;

        // Notificación WhatsApp
        public DateTime? NotifiedAt { get; set; }

        [StringLength(40)]
        public string? NotificationChannel { get; set; }

        /// <summary>Pending | Sent | Failed | Skipped</summary>
        [Required, StringLength(20)]
        public string NotificationStatus { get; set; } = "Pending";

        [StringLength(500)]
        public string? NotificationError { get; set; }

        // Resolución por Soporte
        [StringLength(1000)]
        public string? ResolutionNotes { get; set; }

        public DateTime? ResolvedAt { get; set; }
    }
}
