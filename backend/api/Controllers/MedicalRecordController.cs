using api.Auth;
using api.Infrastructure;
using Domain.Constants;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.EmergencyAccessService;
using Services.MedicalRecordService;
using Services.UserService;

namespace api.Controllers
{
    /// <summary>
    /// Clinical content. Doctors and nurses reach the records of their care team's patients, drafts included (Q-139,
    /// Q-140); patients only their own signed records (R-101). The care team is checked before anything else, and
    /// outside it, as for an unknown id, every call is an empty 403 (Q-140 4, R-111). Doctors and nurses write drafts: a
    /// nurse only the vital signs and notes of visits and stays in her departments (Q-158, Q-159, Q-179). A record is a draft
    /// until the doctor of its appointment, or the doctor named on a stay's record, signs it, and a signed record never changes (R-100). Admins have no access to clinical
    /// content. A doctor or nurse outside the team who holds an active emergency access to the patient reads the list of
    /// that patient, a record and its history, each read audited before it is returned; every write still asks the team
    /// only (Q-170, Q-172, R-151).
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = Roles.Doctor + "," + Roles.Nurse + "," + Roles.Patient)]
    public class MedicalRecordController : HospitalControllerBase
    {
        private readonly IMedicalRecordService _records;
        private readonly IUserService _users;
        private readonly IPatientAccessPolicy _access;
        private readonly ICorrectionService _corrections;
        private readonly IEmergencyAccessService _emergency;

        public MedicalRecordController(IMedicalRecordService records, IUserService users, IPatientAccessPolicy access,
            ICorrectionService corrections, IEmergencyAccessService emergency)
        {
            _records = records;
            _users = users;
            _access = access;
            _corrections = corrections;
            _emergency = emergency;
        }

        /// <summary>
        /// Doctors and nurses see the records of their care team (optionally of one patient); patients only their own
        /// signed ones. A patient outside the team is simply left out, unless the caller holds an emergency access to the
        /// patient of <paramref name="patientId"/>: then that patient's records, drafts included, audited (Q-170). The list
        /// without a patient shows the team only.
        /// </summary>
        [HttpGet]
        [ProducesResponseType<IReadOnlyList<MedicalRecordDto>>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetMedicalRecords([FromQuery] int? patientId, CancellationToken cancellationToken)
        {
            if (patientId is { } onlyPatient && _access.ReadsAsClinicalStaff)
            {
                var read = await _access.CheckReadAsync(onlyPatient, StaffScope.ClinicalStaff, cancellationToken);
                if (read.EmergencyGrantId is { } grantId)
                {
                    var records = await _records.GetOfPatientForStaffAsync(onlyPatient, cancellationToken);
                    // Recorded before anything is returned: without its trace the read fails with no content (Q-172).
                    await _emergency.AuditReadAsync(grantId, onlyPatient, EmergencyRead.List, null, cancellationToken);
                    return Ok(records);
                }
            }

            var scope = await _access.ListScopeAsync(StaffScope.ClinicalStaff, cancellationToken);
            // Only clinical staff see drafts (R-101), and only of their team (Q-140).
            if (scope.Team is { } team) return Ok(await _records.GetForCareTeamAsync(team, patientId, cancellationToken));
            if (scope.OnlyPatientId is { } own) return Ok(await _records.GetSignedOfPatientAsync(own, cancellationToken));
            return Ok(Array.Empty<MedicalRecordDto>());
        }

        /// <summary>
        /// 404 only for the care team asking for a deleted draft (Q-135); an unknown id is 403, as outside the team. Under
        /// emergency access the read is audited before it is returned (Q-172).
        /// </summary>
        [HttpGet("{id}")]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetMedicalRecordById([FromRoute] int id, CancellationToken cancellationToken)
        {
            // For a patient a draft does not exist: their own draft gets the same answer as an unknown id (R-101).
            var staffView = _access.ReadsAsClinicalStaff;
            var (refused, grantId, patientId) = await RefuseOutsideReadAccessAsync(id, staffView, cancellationToken);
            if (refused != null) return refused;

            var record = await _records.GetByIdAsync(id, includeDrafts: staffView, cancellationToken);
            if (record == null) return NotFoundProblem(NotFoundMessage(id));
            if (grantId is { } recordGrant)
                await _emergency.AuditReadAsync(recordGrant, patientId!.Value, EmergencyRead.Record, id, cancellationToken);
            return Ok(record);
        }

        [HttpPost]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status201Created)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CreateMedicalRecord([FromBody] MedicalRecordCreateDto dto, CancellationToken cancellationToken)
        {
            // The author comes from the caller's account, so nobody writes as someone else.
            var (editor, refused) = await CurrentEditorAsync(cancellationToken);
            if (refused != null) return refused;

            var result = await _records.CreateAsync(dto, editor!, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetMedicalRecordById), new { id = result.Value!.Id }, result.Value)
                : FromResult(result);
        }

        /// <summary>
        /// Any doctor of the care team, and a nurse of the visit's or stay's department, may edit a draft; a nurse only its vital signs
        /// and notes (Q-159). Every change is kept as a new revision with its editor. A signed record (409) and a stale
        /// revision (409, R-056) are refused.
        /// </summary>
        [HttpPut("{id}")]
        [ProducesResponseType<MedicalRecordDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> UpdateMedicalRecord([FromRoute] int id, [FromBody] MedicalRecordUpdateDto dto, CancellationToken cancellationToken)
        {
            // Before anything else, so an outsider learns nothing from the answer and changes nothing (R-111).
            var refused = await RefuseOutsideCareTeamAsync(id, staffView: true, cancellationToken);
            if (refused != null) return refused;

            var (editor, notLinked) = await CurrentEditorAsync(cancellationToken);
            if (notLinked != null) return notLinked;

            return FromResult(await _records.UpdateAsync(id, dto, editor!, cancellationToken));
        }

        /// <summary>
        /// The doctor of the record's appointment, or named on a stay's record, signs the revision they saw (Q-136, Q-179); from then on the record never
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
            var refused = await RefuseOutsideCareTeamAsync(id, staffView: true, cancellationToken);
            if (refused != null) return refused;

            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            if (doctorId == null)
                return ForbiddenProblem("This account is not linked to a doctor profile");

            return FromResult(await _records.SignAsync(id, dto, doctorId.Value, cancellationToken));
        }

        /// <summary>
        /// The record's doctor, or the nurse who started it, deletes a draft written by mistake; it is hidden and its history
        /// kept (Q-135, R-105).
        /// </summary>
        [HttpDelete("{id}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> DeleteMedicalRecord([FromRoute] int id, CancellationToken cancellationToken)
        {
            var refused = await RefuseOutsideCareTeamAsync(id, staffView: true, cancellationToken);
            if (refused != null) return refused;

            var (editor, notLinked) = await CurrentEditorAsync(cancellationToken);
            if (notLinked != null) return notLinked;

            var result = await _records.DeleteDraftAsync(id, editor!, cancellationToken);
            return result.Success ? NoContent() : FromResult(result);
        }

        /// <summary>
        /// Every version of the record with who changed what and when, also of a deleted draft (Q-135). Doctors and
        /// nurses of the care team only, and a holder of an emergency access to the patient, audited (Q-170, Q-172).
        /// </summary>
        [HttpGet("{id}/history")]
        [ProducesResponseType<IReadOnlyList<MedicalRecordRevisionDto>>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetMedicalRecordHistory([FromRoute] int id, CancellationToken cancellationToken)
        {
            var (refused, grantId, patientId) = await RefuseOutsideReadAccessAsync(id, staffView: true, cancellationToken);
            if (refused != null) return refused;

            var history = await _records.GetHistoryAsync(id, cancellationToken);
            if (history == null) return NotFoundProblem(NotFoundMessage(id));
            if (grantId is { } historyGrant)
                await _emergency.AuditReadAsync(historyGrant, patientId!.Value, EmergencyRead.History, id, cancellationToken);
            return Ok(history);
        }

        /// <summary>
        /// A doctor of the care team, or a nurse of the visit's or stay's department for vital signs and notes, adds an addendum to a
        /// signed record (Q-163). The signed content never changes (R-146); a draft gets 409.
        /// </summary>
        [HttpPost("{id}/addenda")]
        [ProducesResponseType<MedicalRecordAddendumDto>(StatusCodes.Status201Created)]
        [Authorize(Policy = Policies.ClinicalStaff)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> AddAddendum([FromRoute] int id, [FromBody] MedicalRecordAddendumCreateDto dto,
            CancellationToken cancellationToken)
        {
            var refused = await RefuseOutsideCareTeamAsync(id, staffView: true, cancellationToken);
            if (refused != null) return refused;

            var (editor, notLinked) = await CurrentEditorAsync(cancellationToken);
            if (notLinked != null) return notLinked;

            var result = await _corrections.AddAddendumAsync(id, dto, editor!, cancellationToken);
            return result.Success ? StatusCode(StatusCodes.Status201Created, result.Value) : FromResult(result);
        }

        /// <summary>
        /// A patient asks for a correction of one of their signed records (Q-164). Another patient's record, their own
        /// draft and an unknown id get the same empty 403 (R-147, R-148).
        /// </summary>
        [HttpPost("{id}/correction-requests")]
        [ProducesResponseType<CorrectionRequestDto>(StatusCodes.Status201Created)]
        [Authorize(Policy = Policies.PatientOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> RequestCorrection([FromRoute] int id, [FromBody] CorrectionRequestCreateDto dto,
            CancellationToken cancellationToken)
        {
            var refused = await RefuseOutsideCareTeamAsync(id, staffView: false, cancellationToken);
            if (refused != null) return refused;

            var result = await _corrections.RequestAsync(id, dto, cancellationToken);
            return result.Success ? StatusCode(StatusCodes.Status201Created, result.Value) : FromResult(result);
        }

        /// <summary>
        /// A patient's own correction requests with their outcome; for a doctor, the open requests of their care team's
        /// patients (Q-167). A doctor holding an emergency access to the patient of <paramref name="patientId"/> gets that
        /// patient's open requests instead, read only and audited (Q-170, 2026-12-23); a nurse sees none, even then.
        /// </summary>
        [HttpGet("correction-requests")]
        [ProducesResponseType<IReadOnlyList<CorrectionRequestDto>>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.DoctorOrPatient)]
        public async Task<IActionResult> GetCorrectionRequests([FromQuery] int? patientId, CancellationToken cancellationToken)
        {
            if (patientId is { } onlyPatient && _access.ReadsAsClinicalStaff)
            {
                var read = await _access.CheckReadAsync(onlyPatient, StaffScope.ClinicalStaff, cancellationToken);
                if (read.EmergencyGrantId is { } grantId)
                {
                    var requests = await _corrections.GetOpenOfPatientAsync(onlyPatient, cancellationToken);
                    // Recorded before anything is returned, without the requests' text (Q-172); an empty list too, as for
                    // the records.
                    await _emergency.AuditReadAsync(grantId, onlyPatient, EmergencyRead.CorrectionRequests, null, cancellationToken);
                    return Ok(requests);
                }
            }

            var scope = await _access.ListScopeAsync(StaffScope.ClinicalStaff, cancellationToken);
            if (scope.Team is { } team) return Ok(await _corrections.GetOpenForCareTeamAsync(team, cancellationToken));
            if (scope.OnlyPatientId is { } own) return Ok(await _corrections.GetOfPatientAsync(own, cancellationToken));
            return Ok(Array.Empty<CorrectionRequestDto>());
        }

        /// <summary>A doctor of the care team accepts an open request by writing the addendum that answers it (Q-164).</summary>
        [HttpPost("correction-requests/{id}/accept")]
        [ProducesResponseType<CorrectionRequestDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> AcceptCorrection([FromRoute] int id, [FromBody] MedicalRecordAddendumCreateDto dto,
            CancellationToken cancellationToken)
        {
            var (doctorId, refused) = await DeciderAsync(id, cancellationToken);
            if (refused != null) return refused;
            return FromResult(await _corrections.AcceptAsync(id, dto, doctorId, cancellationToken));
        }

        /// <summary>A doctor of the care team refuses an open request; the reason is shown to the patient (Q-133).</summary>
        [HttpPost("correction-requests/{id}/refuse")]
        [ProducesResponseType<CorrectionRequestDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.DoctorOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> RefuseCorrection([FromRoute] int id, [FromBody] CorrectionRequestRefuseDto dto,
            CancellationToken cancellationToken)
        {
            var (doctorId, refused) = await DeciderAsync(id, cancellationToken);
            if (refused != null) return refused;
            return FromResult(await _corrections.RefuseAsync(id, dto, doctorId, cancellationToken));
        }

        /// <summary>The patient withdraws their own open request; another patient's and an unknown one get the same empty 403.</summary>
        [HttpPost("correction-requests/{id}/withdraw")]
        [ProducesResponseType<CorrectionRequestDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.PatientOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> WithdrawCorrection([FromRoute] int id, CancellationToken cancellationToken)
        {
            var refused = await RefuseOutsideCareTeamAsync(await _corrections.GetRecordIdAsync(id, cancellationToken),
                staffView: false, cancellationToken);
            if (refused != null) return refused;
            return FromResult(await _corrections.WithdrawAsync(id, cancellationToken));
        }

        /// <summary>
        /// The doctor deciding request <paramref name="requestId"/>: the request's record must be in their care team (an
        /// unknown request gets the same empty 403, R-147), and the account linked to a doctor profile.
        /// </summary>
        private async Task<(int DoctorId, IActionResult? Refused)> DeciderAsync(int requestId, CancellationToken cancellationToken)
        {
            var refused = await RefuseOutsideCareTeamAsync(await _corrections.GetRecordIdAsync(requestId, cancellationToken),
                staffView: true, cancellationToken);
            if (refused != null) return (0, refused);
            var doctorId = await _users.GetCurrentDoctorIdAsync(cancellationToken);
            return doctorId is { } doctor ? (doctor, null) : (0, ForbiddenProblem("This account is not linked to a doctor profile"));
        }

        /// <summary>
        /// For a read: the empty 403 for a record outside the caller's care team without an active emergency access to its
        /// patient, or one that does not exist (Q-140 4, Q-170); otherwise null, with the emergency access to audit (null
        /// for a team read) and the record's patient.
        /// </summary>
        private async Task<(IActionResult? Refused, int? GrantId, int? PatientId)> RefuseOutsideReadAccessAsync(int id,
            bool staffView, CancellationToken cancellationToken)
        {
            var patientId = await _records.GetPatientIdAsync(id, staffView, cancellationToken);
            var read = await _access.CheckReadAsync(patientId, StaffScope.ClinicalStaff, cancellationToken);
            return read.Decision == AccessDecision.Allow
                ? (null, read.EmergencyGrantId, patientId)
                : (Denied(read.Decision, NotFoundMessage(id)), null, null);
        }

        /// <summary>
        /// For a write: the empty 403 for a record outside the caller's care team, or one that does not exist (Q-140 4);
        /// emergency access never counts (R-151). Null when the caller may go on. <paramref name="staffView"/> as in <see cref="IMedicalRecordService.GetPatientIdAsync"/>.
        /// </summary>
        private async Task<IActionResult?> RefuseOutsideCareTeamAsync(int? id, bool staffView, CancellationToken cancellationToken)
        {
            var patientId = id is { } recordId ? await _records.GetPatientIdAsync(recordId, staffView, cancellationToken) : null;
            var decision = await _access.CheckAsync(patientId, StaffScope.ClinicalStaff, cancellationToken);
            return decision == AccessDecision.Allow ? null : Denied(decision, NotFoundMessage(id ?? 0));
        }

        /// <summary>
        /// The doctor or the nurse linked to the caller, with the nurse's departments from her care team (Q-140); a 403 with
        /// the reason when the account is not linked to a profile of its role.
        /// </summary>
        private async Task<(RecordEditor? Editor, IActionResult? Refused)> CurrentEditorAsync(CancellationToken cancellationToken)
        {
            var team = (await _access.ListScopeAsync(StaffScope.ClinicalStaff, cancellationToken)).Team;
            var editor = await _records.GetCurrentEditorAsync(team, cancellationToken);
            return editor.Success ? (editor.Value, null) : (null, FromResult(editor));
        }

        private static string NotFoundMessage(int id) => $"Medical record with ID {id} not found";
    }
}
