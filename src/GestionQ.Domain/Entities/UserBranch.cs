using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace GestionQ.Domain.Entities
{
    public class UserBranch
    {
        public int Id { get; set; }

        [Required]
        public string UserId { get; set; } = string.Empty;
        public IdentityUser? User { get; set; }

        [Required]
        public int BranchId { get; set; }
        public Branch? Branch { get; set; }

        public bool IsDefault { get; set; } = false;
    }
}
