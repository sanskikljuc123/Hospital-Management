using api.Auth;
using api.Infrastructure;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.AdmissionService;

namespace api.Controllers
{
    /// <summary>
    /// Stays in the hospital (F-22, Q-177 … Q-196). All staff read every stay, which holds no clinical content (Q-181); a
    /// patient reads their own, without cancelled ones. A doctor or nurse admits to their own department, a doctor of the
    /// current department transfers, changes the responsible doctor and discharges, and an administrator only reopens a
    /// mistaken discharge and undoes a mistaken transfer. Who reads medical records through a stay is the care team's rule (R-158).
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class AdmissionController : HospitalControllerBase
    {
        private readonly IAdmissionService _admissions;
        private readonly IPatientAccessPolicy _access;

        public AdmissionController(IAdmissionService admissions, IPatientAccessPolicy access)
        {
            _admissions = admissions;
            _access = access;
        }

        /// <summary>Staff see all stays (optionally of one patient), latest first; patients only their own, without cancelled ones.</summary>
        [HttpGet]
        [ProducesResponseType<IReadOnlyList<AdmissionDto>>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAdmissions([FromQuery] int? patientId, CancellationToken cancellationToken)
        {
            var scope = await _access.ListScopeAsync(StaffScope.Staff, cancellationToken);
            if (scope.IsEmpty) return Ok(Array.Empty<AdmissionDto>());
            if (!scope.AllPatients) patientId = scope.OnlyPatientId;

            return Ok(await _admissions.GetAllAsync(patientId, includeCancelled: scope.AllPatients, cancellationToken));
        }

        /// <summary>For a patient a cancelled stay does not exist: it gets the same empty 403 as another patient's or an unknown id.</summary>
        [HttpGet("{id}")]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetAdmissionById([FromRoute] int id, CancellationToken cancellationToken)
        {
            var scope = await _access.ListScopeAsync(StaffScope.Staff, cancellationToken);
            var admission = await _admissions.GetByIdAsync(id, includeCancelled: scope.AllPatients, cancellationToken);
            var decision = await _access.CheckAsync(admission?.PatientId, StaffScope.Staff, cancellationToken);
            return decision == AccessDecision.Allow ? Ok(admission) : Denied(decision, $"Admission with ID {id} not found");
        }

        /// <summary>Admits a patient to the caller's own department, now or up to 24 hours back (Q-177, Q-180).</summary>
        [HttpPost]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CreateAdmission([FromBody] AdmissionCreateDto dto, CancellationToken cancellationToken)
        {
            var result = await _admissions.AdmitAsync(dto, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetAdmissionById), new { id = result.Value!.Id }, result.Value)
                : FromResult(result);
        }

        /// <summary>
        /// A doctor of the current department moves the patient to another one, now or up to 24 hours back (Q-178, Q-188), or
        /// enters a transfer missed until after the discharge, at any time before it (Q-209, Q-210).
        /// </summary>
        [HttpPost("{id}/transfer")]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> TransferAdmission([FromRoute] int id, [FromBody] AdmissionTransferDto dto,
            CancellationToken cancellationToken) =>
            FromResult(await _admissions.TransferAsync(id, dto, cancellationToken));

        /// <summary>A doctor of the current department makes another doctor of it responsible for the patient (Q-187).</summary>
        [HttpPost("{id}/responsible-doctor")]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> ChangeResponsibleDoctor([FromRoute] int id, [FromBody] AdmissionResponsibleDoctorDto dto,
            CancellationToken cancellationToken) =>
            FromResult(await _admissions.ChangeResponsibleDoctorAsync(id, dto, cancellationToken));

        /// <summary>A doctor of the patient's department ends the stay, now or at an earlier time after the admission (Q-180).</summary>
        [HttpPost("{id}/discharge")]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> DischargeAdmission([FromRoute] int id, [FromBody] AdmissionDischargeDto dto,
            CancellationToken cancellationToken) =>
            FromResult(await _admissions.DischargeAsync(id, dto, cancellationToken));

        /// <summary>A doctor of the department, or the nurse who admitted, undoes a mistaken admission (Q-180, Q-183).</summary>
        [HttpPost("{id}/cancel")]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CancelAdmission([FromRoute] int id, CancellationToken cancellationToken) =>
            FromResult(await _admissions.CancelAsync(id, cancellationToken));

        /// <summary>Admin only: reopens a discharge entered by mistake, with a mandatory reason (Q-180, Q-185).</summary>
        [HttpPost("{id}/correct-discharge")]
        [Authorize(Policy = Policies.AdminOnly)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CorrectAdmissionDischarge([FromRoute] int id, [FromBody] AdmissionDischargeCorrectionDto dto,
            CancellationToken cancellationToken) =>
            FromResult(await _admissions.CorrectDischargeAsync(id, dto, cancellationToken));

        /// <summary>Admin only: undoes the last transfer, made to the wrong department, with a mandatory reason (Q-196).</summary>
        [HttpPost("{id}/correct-transfer")]
        [Authorize(Policy = Policies.AdminOnly)]
        [ProducesResponseType<AdmissionDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CorrectAdmissionTransfer([FromRoute] int id, [FromBody] AdmissionTransferCorrectionDto dto,
            CancellationToken cancellationToken) =>
            FromResult(await _admissions.CorrectTransferAsync(id, dto, cancellationToken));
    }
}
