using System.Text.Json.Serialization;

namespace Domain.Entities
{
    /// <summary>
    /// A nurse's profile, linked by an administrator to her login account (Q-139 1). Her department decides which
    /// patients' medical records she reads: the patients with a counting appointment in that department (Q-140).
    /// </summary>
    public class Nurse
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        /// <summary>Without a department the nurse reaches no medical record (Q-140 4).</summary>
        public int? DepartmentId { get; set; }
        [JsonIgnore]
        public virtual Department? Department { get; set; }
        /// <summary>Linked login account, if the nurse has one.</summary>
        public int? UserId { get; set; }
        [JsonIgnore]
        public virtual User? User { get; set; }
        public virtual ICollection<NurseAssignment> Assignments { get; set; } = new List<NurseAssignment>();
    }

    /// <summary>
    /// A nurse working in another department for a limited time (Q-139 4, Q-140 5). It counts from
    /// <see cref="StartsAt"/> until just before <see cref="EndsAt"/>, at most 14 × 24 hours; an administrator may end it
    /// early, which moves <see cref="EndsAt"/> to that moment. Rows are kept after the end, so the history stays.
    /// </summary>
    public class NurseAssignment
    {
        public int Id { get; set; }
        public int NurseId { get; set; }
        [JsonIgnore]
        public virtual Nurse? Nurse { get; set; }
        /// <summary>Null once the department is deleted: the assignment then gives no access.</summary>
        public int? DepartmentId { get; set; }
        [JsonIgnore]
        public virtual Department? Department { get; set; }
        public DateTime StartsAt { get; set; }
        public DateTime EndsAt { get; set; }
        /// <summary>When an administrator ended the assignment before its planned end.</summary>
        public DateTime? EndedEarlyAt { get; set; }
        /// <summary>Keycloak subject of the administrator who made the assignment.</summary>
        public string? CreatedBy { get; set; }
    }
}
