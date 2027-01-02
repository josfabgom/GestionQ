using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class AuditLog
    {
        public int Id { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.Now;

        [MaxLength(100)]
        public string? UserId { get; set; }

        [MaxLength(150)]
        public string UserName { get; set; } = "Sistema";

        [Required]
        [MaxLength(60)]
        public string Module { get; set; } = string.Empty;

        [Required]
        [MaxLength(60)]
        public string Action { get; set; } = string.Empty;

        [MaxLength(80)]
        public string? EntityName { get; set; }

        [MaxLength(60)]
        public string? EntityId { get; set; }

        [Required]
        [MaxLength(400)]
        public string Summary { get; set; } = string.Empty;

        public string? Details { get; set; }

        public int? BranchId { get; set; }

        [MaxLength(64)]
        public string? IpAddress { get; set; }

        [MaxLength(20)]
        public string Severity { get; set; } = "Info"; // Info, Warning, Critical
    }
}
