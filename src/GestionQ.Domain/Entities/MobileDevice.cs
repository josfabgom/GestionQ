using System;
using System.ComponentModel.DataAnnotations;

namespace GestionQ.Domain.Entities
{
    public class MobileDevice
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(64)]
        public string DeviceToken { get; set; } = string.Empty;

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = "Celular Escáner";

        [MaxLength(100)]
        public string? OperatorName { get; set; }

        [MaxLength(120)]
        public string? DeviceModel { get; set; }

        public int? BranchId { get; set; }
        public Branch? Branch { get; set; }

        /// <summary>Si es true, el celular queda bloqueado a operar únicamente en BranchId.</summary>
        public bool LockBranch { get; set; } = false;

        public bool CanAdjustStock { get; set; } = true;
        public bool CanUpdatePrices { get; set; } = true;
        public bool CanPrintLabels { get; set; } = true;

        public bool IsBlocked { get; set; } = false;

        public DateTime PairedAt { get; set; } = DateTime.Now;
        public DateTime LastSeenAt { get; set; } = DateTime.Now;

        [MaxLength(64)]
        public string? LastIpAddress { get; set; }

        public int ScansCount { get; set; } = 0;
    }
}
