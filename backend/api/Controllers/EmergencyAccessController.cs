using api.Auth;
using api.Infrastructure;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.EmergencyAccessService;

namespace api.Controllers
{
    /// <summary>
    /// Emergency access (Q-170 … Q-174, F-21): a linked doctor or nurse outside a patient's care team opens read-only
    /// access to the patient's records for exactly 24 hours, with a reason; the holder or an administrator ends it early.
    /// Every grant, read and end is audited on the patient (Q-172). Administrators never open one, and patients never see
    /// one (Q-174).
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class EmergencyAccessController : HospitalControllerBase
    {
        private readonly IEmergencyAccessService _emergency;
        private readonly IPatientAccessPolicy _access;

        public EmergencyAccessController(IEmergencyAccessService emergency, IPatientAccessPolicy access)
        {
            _emergency = emergency;
            _access = access;
        }

        /// <summary>
        /// Opens access for the caller: 400 for a reason that is not valid, 404 for an unknown patient, 409 for an archived
        /// patient, one already in the caller's care team, a second access to the same patient, one an
        /// administrator ended less than 24 hours ago (Q-215) and a fourth active access.
        /// </summary>
        [HttpPost]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<EmergencyAccessGrantDto>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> GrantEmergencyAccess([FromBody] EmergencyAccessCreateDto dto, CancellationToken cancellationToken)
        {
            var result = await _emergency.GrantAsync(dto, cancellationToken);
            return result.Success ? StatusCode(StatusCodes.Status201Created, result.Value) : FromResult(result);
        }

        /// <summary>
        /// How the caller reaches the patient's records now: in the care team, under their own emergency access (with its
        /// end), or not at all. Never someone else's access (R-156); an unknown patient is answered as one outside the team.
        /// </summary>
        [HttpGet("patient/{id}")]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<EmergencyAccessStatusDto>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetEmergencyAccessStatus([FromRoute] int id, CancellationToken cancellationToken)
        {
            var patientId = id;
            var read = await _access.CheckReadAsync(patientId, StaffScope.ClinicalStaff, cancellationToken);
            if (read.Decision != AccessDecision.Allow) return Ok(new EmergencyAccessStatusDto { Access = PatientRecordAccess.None });
            if (read.EmergencyGrantId == null) return Ok(new EmergencyAccessStatusDto { Access = PatientRecordAccess.CareTeam });

            var grant = await _emergency.GetActiveGrantAsync(patientId, cancellationToken);
            return Ok(grant == null
                ? new EmergencyAccessStatusDto { Access = PatientRecordAccess.None }
                : new EmergencyAccessStatusDto { Access = PatientRecordAccess.Emergency, GrantId = grant.Id, EndsAt = grant.EndsAt });
        }

        /// <summary>The holder or an administrator ends the access at once; anyone else, and an unknown id, get an empty 403.</summary>
        [HttpPost("{id}/end")]
        // Authorization mutant accepted: removed : EmergencyAccessService.EndAsync refuses everyone but the holder and an administrator with the same empty 403 (EndEmergencyAccess_ByOtherStaffPatientOrUnknownId_SameEmpty403_AccessStays)
        // Authorization mutant accepted: role+:Patient : a patient never holds a grant, so EndAsync refuses them with the same empty 403 (EndEmergencyAccess_ByOtherStaffPatientOrUnknownId_SameEmpty403_AccessStays)
        [Authorize(Policy = Policies.Staff)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> EndEmergencyAccess([FromRoute] int id, CancellationToken cancellationToken)
        {
            var result = await _emergency.EndAsync(id, cancellationToken);
            return result.Success ? NoContent() : FromResult(result);
        }
    }
}
