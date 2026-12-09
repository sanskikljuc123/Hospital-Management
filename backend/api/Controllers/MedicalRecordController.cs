using api.Auth;
using api.Infrastructure;
using Domain.Constants;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.MedicalRecordService;
using Services.UserService;

namespace api.Controllers
{
    /// <summary>
    /// Clinical content. Doctors and nurses can read every record, drafts included; patients only their own signed
    /// records (R-101). Only doctors write: a record is a draft until the doctor of its appointment signs it, and a
    /// signed record never changes (R-100). Admins have no access to clinical content.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = Roles.Doctor + "," + Roles.Nurse + "," + Roles.Patient)]
    public class MedicalRecordController : HospitalControllerBase
    {
        private readonly IMedicalRecordService _records;
        private readonly IUserService _users;
        private readonly IPatientAccessPolicy _access;

        public MedicalRecordController(IMedicalRecordService records, IUserService users, IPatientAccessPolicy access)
        {
            _records = records;
            _users = users;
            _access = access;
        }

        /// <summary>Doctors and nurses see all records (optionally filtered); patients only their own signed ones.</summary>
        [HttpGet]
        [ProducesResponseType<IReadOnlyList<MedicalRecordDto>>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetMedicalRecords([FromQuery] int? patientId, CancellationToken cancellationToken)
        {
            var scope = await _access.ListScopeAsync(StaffScope.ClinicalStaff, cancellationToken);
            if (scope.IsEmpty) return Ok(Array.Empty<MedicalRecordDto>());
            if (!scope.AllPatients) patientId = scope.OnlyPatientId;

            // Only clinical staff see drafts (R-101).
            return Ok(await _records.GetAllAsync(patientId, includeDrafts: scope.AllPatients, cancellationToken));
        }

        [HttpGet("{id}")]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetMedicalRecordById([FromRoute] int id, CancellationToken cancellationToken)
        {
            // For a patient a draft does not exist: their own draft gets the same answer as an unknown id (R-101).
            var scope = await _access.ListScopeAsync(StaffScope.ClinicalStaff, cancellationToken);
            var record = await _records.GetByIdAsync(id, includeDrafts: scope.AllPatients, cancellationToken);
            var decision = await _access.CheckAsync(record?.PatientId, StaffScope.ClinicalStaff, cancellationToken);
            return decision == AccessDecision.Allow ? Ok(record) : Denied(decision, $"Medical record with ID {id} not found");
        }

        [HttpPost]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status201Created)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CreateMedicalRecord([FromBody] MedicalRecordCreateDto dto, CancellationToken cancellationToken)
        {
            // The author comes from the caller's account, so a doctor cannot sign as someone else.
            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            if (doctorId == null)
                return ForbiddenProblem("This account is not linked to a doctor profile");

            var result = await _records.CreateAsync(dto, doctorId.Value, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetMedicalRecordById), new { id = result.Value!.Id }, result.Value)
                : FromResult(result);
        }

        /// <summary>
        /// Any doctor may edit a draft (phase A; the care team comes later); every change is kept as a new revision with
        /// its editor. A signed record (409) and a stale revision (409, R-056) are refused.
        /// </summary>
        [HttpPut("{id}")]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> UpdateMedicalRecord([FromRoute] int id, [FromBody] MedicalRecordUpdateDto dto, CancellationToken cancellationToken)
        {
            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            if (doctorId == null)
                return ForbiddenProblem("This account is not linked to a doctor profile");

            return FromResult(await _records.UpdateAsync(id, dto, doctorId.Value, cancellationToken));
        }

        /// <summary>
        /// The doctor of the record's appointment signs the revision they saw (Q-136); from then on the record never
        /// changes (R-100).
        /// </summary>
        [HttpPost("{id}/sign")]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> SignMedicalRecord([FromRoute] int id, [FromBody] MedicalRecordSignDto dto, CancellationToken cancellationToken)
        {
            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            if (doctorId == null)
                return ForbiddenProblem("This account is not linked to a doctor profile");

            return FromResult(await _records.SignAsync(id, dto, doctorId.Value, cancellationToken));
        }

        /// <summary>The author deletes a draft written by mistake; it is hidden and its history kept (Q-135, R-105).</summary>
        [HttpDelete("{id}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> DeleteMedicalRecord([FromRoute] int id, CancellationToken cancellationToken)
        {
            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            // An unknown id is 404 for every doctor, linked or not, as for PUT and sign (whose body is checked first):
            // doctors read every record, so its existence is no secret to them.
            if (doctorId == null)
                return await _records.GetByIdAsync(id, cancellationToken: cancellationToken) == null
                    ? NotFoundProblem($"Medical record with ID {id} not found")
                    : ForbiddenProblem("This account is not linked to a doctor profile");

            var result = await _records.DeleteDraftAsync(id, doctorId.Value, cancellationToken);
            return result.Success ? NoContent() : FromResult(result);
        }

        /// <summary>
        /// Every version of the record with who changed what and when, also of a deleted draft (Q-135). Doctors and
        /// nurses only.
        /// </summary>
        [HttpGet("{id}/history")]
        [ProducesResponseType<IReadOnlyList<MedicalRecordRevisionDto>>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetMedicalRecordHistory([FromRoute] int id, CancellationToken cancellationToken)
        {
            var history = await _records.GetHistoryAsync(id, cancellationToken);
            return history == null ? NotFoundProblem($"Medical record with ID {id} not found") : Ok(history);
        }
    }
}
