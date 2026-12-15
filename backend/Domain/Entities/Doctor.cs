using System.Text.Json.Serialization;

namespace Domain.Entities
{
    public class Doctor
    {
        public int Id { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public DateTime? Birthday { get; set; }
        public string? Address { get; set; }
        public int? DepartmentId { get; set; }
        [JsonIgnore]
        public virtual Department? Department { get; set; }
        /// <summary>
        /// Official email, trimmed and in lower case, unique among doctors and nurses (Q-147). The doctor's account is
        /// linked by it at sign-in. Null on profiles created before the field existed and not linked to an account then.
        /// </summary>
        public string? Email { get; set; }
        /// <summary>HR employee number, trimmed, unique among doctors and nurses (Q-147). Null only on older profiles.</summary>
        public string? EmployeeNumber { get; set; }
        /// <summary>Linked login account, if the doctor has one.</summary>
        public int? UserId { get; set; }
        [JsonIgnore]
        public virtual User? User { get; set; }
        public virtual ICollection<DoctorService> DoctorServices { get; set; } = new List<DoctorService>();

    }
}
