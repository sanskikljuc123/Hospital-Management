using api.Auth;
using api.Infrastructure;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.DoctorService;

namespace api.Controllers
{
    /// <summary>Doctor directory: readable by every hospital role, maintained by administrators.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class DoctorController : HospitalControllerBase
    {
        private readonly IDoctorService _doctors;
        private readonly IAuthorizationService _authorization;

        public DoctorController(IDoctorService doctors, IAuthorizationService authorization)
        {
            _doctors = doctors;
            _authorization = authorization;
        }

        [HttpGet]
        [ProducesResponseType<IReadOnlyList<DoctorDto>>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAllDoctors(CancellationToken cancellationToken)
        {
            var doctors = await _doctors.GetAllAsync(cancellationToken);
            return Ok(await SeesStaffFieldsAsync() ? doctors : doctors.Select(d => d.WithoutStaffFields()).ToList());
        }

        [HttpGet("{id}")]
        [ProducesResponseType<DoctorDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetDoctorById([FromRoute] int id, CancellationToken cancellationToken)
        {
            var doctor = await _doctors.GetByIdAsync(id, cancellationToken);
            if (doctor == null) return NotFoundProblem($"Doctor with ID {id} not found");
            return Ok(await SeesStaffFieldsAsync() ? doctor : doctor.WithoutStaffFields());
        }

        /// <summary>
        /// A doctor's email, employee number and account are HR data: administrators only. Patients, doctors and nurses
        /// see the directory without them (Q-147 1, R-132). Decided by the administrators' policy, as every other admin
        /// right (ARCHITECTURE D-9: controllers do not check roles themselves).
        /// </summary>
        private async Task<bool> SeesStaffFieldsAsync() =>
            (await _authorization.AuthorizeAsync(User, Policies.AdminOnly)).Succeeded;

        /// <summary>409 when another doctor or a nurse already has the email or the employee number (Q-147 5).</summary>
        [HttpPost]
        [ProducesResponseType<DoctorDto>(StatusCodes.Status201Created)]
        [Authorize(Policy = Policies.AdminOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CreateDoctor([FromBody] DoctorCreationDto dto, CancellationToken cancellationToken)
        {
            var result = await _doctors.CreateAsync(dto, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetDoctorById), new { id = result.Value!.Id }, result.Value)
                : FromResult(result);
        }

        /// <summary>409 for a duplicate email or employee number, or a new email of a linked doctor (Q-147 3).</summary>
        [HttpPut("{id}")]
        [ProducesResponseType<DoctorDto>(StatusCodes.Status200OK)]
        [Authorize(Policy = Policies.AdminOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> UpdateDoctor([FromRoute] int id, [FromBody] DoctorCreationDto dto, CancellationToken cancellationToken) =>
            FromResult(await _doctors.UpdateAsync(id, dto, cancellationToken));

        /// <summary>204 when deleted; 409 while the doctor has appointments or medical records.</summary>
        [HttpDelete("{id}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [Authorize(Policy = Policies.AdminOnly)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> DeleteDoctor([FromRoute] int id, CancellationToken cancellationToken) =>
            await _doctors.DeleteAsync(id, cancellationToken) ? NoContent() : NotFoundProblem($"Doctor with ID {id} not found");
    }
}
