using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Domain.Dtos
{
    /// <summary>Input for creating or updating a doctor. <see cref="Id"/> is ignored: the route id wins.</summary>
    public class DoctorCreationDto
    {
        public int? Id { get; set; }
        [Required, MaxLength(100)]
        public string? FirstName { get; set; }
        [Required, MaxLength(100)]
        public string? LastName { get; set; }
        public DateTime? Birthday { get; set; }
        [MaxLength(300)]
        public string? Address { get; set; }
        public int? DepartmentId { get; set; }
        public int[] ServiceIds { get; set; } = Array.Empty<int>();
        /// <summary>Official email; stored trimmed and in lower case, unique among doctors and nurses (Q-147).</summary>
        [Required, EmailAddress, MaxLength(320)]
        public string? Email { get; set; }
        /// <summary>HR employee number; stored trimmed, unique among doctors and nurses (Q-147).</summary>
        [Required, MaxLength(20)]
        public string? EmployeeNumber { get; set; }
    }

    /// <summary>
    /// A doctor as returned by the API. Navigation data is never exposed. The email, the employee number and the linked
    /// account's user name are sent to administrators only; for every other role they are left out (Q-147 1, R-132).
    /// </summary>
    public class DoctorDto
    {
        public int Id { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public DateTime? Birthday { get; set; }
        public string? Address { get; set; }
        public int? DepartmentId { get; set; }
        public int[] ServiceIds { get; set; } = Array.Empty<int>();
        /// <summary>False while the doctor's account is deactivated; the reason is not given (R-055, Q-219).</summary>
        public bool AcceptsAppointments { get; set; }
        /// <summary>Administrators only. Null only on an older profile.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Email { get; set; }
        /// <summary>Administrators only. Null only on an older profile.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EmployeeNumber { get; set; }
        /// <summary>Administrators only: the user name of the linked account; left out while the doctor has not signed in.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LinkedUserName { get; set; }

        /// <summary>
        /// The same doctor as every role but Admin reads it: no HR fields (Q-147 1), no birthday and no home address
        /// (Q-148). A closed list: a field added to <see cref="DoctorDto"/> reaches no one but Admin until it is added
        /// here (Q-151).
        /// </summary>
        public DoctorDirectoryDto WithoutStaffFields() => new()
        {
            Id = Id, FirstName = FirstName, LastName = LastName, DepartmentId = DepartmentId, ServiceIds = ServiceIds,
            AcceptsAppointments = AcceptsAppointments
        };
    }

    /// <summary>A doctor in the directory every hospital role reads: name, department, services and whether they take appointments (Q-151, Q-219).</summary>
    public class DoctorDirectoryDto
    {
        public int Id { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public int? DepartmentId { get; set; }
        public int[] ServiceIds { get; set; } = Array.Empty<int>();
        /// <summary>False while the doctor's account is deactivated; the reason is not given (R-055, Q-219).</summary>
        public bool AcceptsAppointments { get; set; }
    }
}
