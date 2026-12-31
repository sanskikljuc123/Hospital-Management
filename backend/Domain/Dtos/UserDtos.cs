using System.ComponentModel.DataAnnotations;

namespace Domain.Dtos
{
    public class UserDto
    {
        public int Id { get; set; }
        public string KeycloakId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Role { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? LastLoginAt { get; set; }
        public int? DoctorId { get; set; }
        public int? PatientId { get; set; }
        public int? NurseId { get; set; }
    }

    /// <summary>The caller's own profile (GET /api/User/me only): an administrator's view of a user has no departments (Q-204).</summary>
    public class CurrentUserDto : UserDto
    {
        /// <summary>Where the caller works now: a doctor's department, a nurse's own and her active assignment's; empty for others.</summary>
        public IReadOnlyList<int> DepartmentIds { get; set; } = Array.Empty<int>();
    }

    /// <summary>The answer of activating or deactivating an account (R-055).</summary>
    public class UserStatusResultDto : UserDto
    {
        /// <summary>Appointments of the linked doctor that are Scheduled or Confirmed and have not started; 0 without a doctor.</summary>
        public int FutureAppointments { get; set; }
    }

    /// <summary>Links a login account to a doctor, nurse and/or patient record. Null clears the link.</summary>
    public class UserLinkDto
    {
        public int? DoctorId { get; set; }
        public int? PatientId { get; set; }
        /// <summary>The nurse profile whose department decides which records the account reads (Q-139 1).</summary>
        public int? NurseId { get; set; }
    }

    public class UserStatusDto
    {
        public bool IsActive { get; set; }
    }

    public class DepartmentDto
    {
        public int Id { get; set; }
        [Required, MaxLength(200)]
        public string Name { get; set; } = string.Empty;
        [MaxLength(1000)]
        public string? Description { get; set; }
    }

    public class AuditLogDto
    {
        public long Id { get; set; }
        public DateTime Timestamp { get; set; }
        public string Action { get; set; } = string.Empty;
        public string? EntityType { get; set; }
        public string? EntityId { get; set; }
        public string? UserId { get; set; }
        public string? UserName { get; set; }
        public string? IpAddress { get; set; }
        public string? Details { get; set; }
        public bool Success { get; set; }
    }
}
