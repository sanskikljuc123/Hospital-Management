using System.ComponentModel.DataAnnotations;

namespace Domain.Dtos
{
    /// <summary>Input for creating or updating a nurse profile (Q-139 1). Administrators only.</summary>
    public class NurseSaveDto
    {
        [Required, MaxLength(100)]
        public string? FirstName { get; set; }
        [Required, MaxLength(100)]
        public string? LastName { get; set; }
        /// <summary>Without a department the nurse reaches no medical record (Q-140 4).</summary>
        public int? DepartmentId { get; set; }
        /// <summary>Official email; stored trimmed and in lower case, unique. Her account is linked by it (Q-143).</summary>
        [Required, EmailAddress, MaxLength(320)]
        public string? Email { get; set; }
        /// <summary>HR employee number; stored trimmed, unique (Q-143 1).</summary>
        [Required, MaxLength(20)]
        public string? EmployeeNumber { get; set; }
    }

    /// <summary>A nurse profile as returned to administrators, with the user name of the linked account (Q-143).</summary>
    public class NurseDto
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public int? DepartmentId { get; set; }
        /// <summary>The department of the assignment that is active now; null without one.</summary>
        public int? AssignedDepartmentId { get; set; }
        /// <summary>When the active assignment ends; null without one.</summary>
        public DateTime? AssignmentEndsAt { get; set; }
        /// <summary>Null only on a profile created before the field existed.</summary>
        public string? Email { get; set; }
        /// <summary>Null only on a profile created before the field existed.</summary>
        public string? EmployeeNumber { get; set; }
        /// <summary>The user name of the linked account; null while the nurse has not signed in yet (Q-143 5).</summary>
        public string? LinkedUserName { get; set; }
    }

    /// <summary>A nurse's temporary work in another department (Q-140 5).</summary>
    public class NurseAssignmentDto
    {
        public int Id { get; set; }
        public int NurseId { get; set; }
        public int? DepartmentId { get; set; }
        public DateTime StartsAt { get; set; }
        public DateTime EndsAt { get; set; }
    }

    /// <summary>
    /// Assigns a nurse to another department from now until <see cref="EndsAt"/>, at most 14 × 24 hours later
    /// (Q-140 5). The end carries a time zone: Z or an offset.
    /// </summary>
    public class NurseAssignmentCreateDto
    {
        [Required]
        public int? DepartmentId { get; set; }
        [Required]
        public DateTime? EndsAt { get; set; }
    }
}
