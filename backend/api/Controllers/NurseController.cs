using api.Auth;
using api.Infrastructure;
using Domain.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.NurseService;

namespace api.Controllers
{
    /// <summary>
    /// Nurse profiles and their temporary assignments to another department (Q-139, Q-140). Administrators only: a
    /// nurse's department decides whose medical records she reads, but nothing here returns a patient or clinical content.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Policy = Policies.AdminOnly)]
    public class NurseController : HospitalControllerBase
    {
        private readonly INurseService _nurses;

        public NurseController(INurseService nurses) => _nurses = nurses;

        [HttpGet]
        [ProducesResponseType<IReadOnlyList<NurseDto>>(StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAllNurses(CancellationToken cancellationToken) =>
            Ok(await _nurses.GetAllAsync(cancellationToken));

        [HttpGet("{id}")]
        [ProducesResponseType<NurseDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> GetNurseById([FromRoute] int id, CancellationToken cancellationToken)
        {
            var nurse = await _nurses.GetByIdAsync(id, cancellationToken);
            return nurse == null ? NotFoundProblem($"Nurse with ID {id} not found") : Ok(nurse);
        }

        [HttpPost]
        [ProducesResponseType<NurseDto>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> CreateNurse([FromBody] NurseSaveDto dto, CancellationToken cancellationToken)
        {
            var result = await _nurses.CreateAsync(dto, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetNurseById), new { id = result.Value!.Id }, result.Value)
                : FromResult(result);
        }

        [HttpPut("{id}")]
        [ProducesResponseType<NurseDto>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> UpdateNurse([FromRoute] int id, [FromBody] NurseSaveDto dto, CancellationToken cancellationToken) =>
            FromResult(await _nurses.UpdateAsync(id, dto, cancellationToken));

        /// <summary>
        /// Assigns the nurse to another department from now until <c>endsAt</c>, at most 14 × 24 hours later; 409 while
        /// another assignment is active (Q-140 5).
        /// </summary>
        [HttpPost("{id}/assignment")]
        [ProducesResponseType<NurseAssignmentDto>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
        public async Task<IActionResult> AssignNurse([FromRoute] int id, [FromBody] NurseAssignmentCreateDto dto, CancellationToken cancellationToken)
        {
            var result = await _nurses.AssignAsync(id, dto, cancellationToken);
            return result.Success
                ? CreatedAtAction(nameof(GetNurseById), new { id }, result.Value)
                : FromResult(result);
        }

        /// <summary>Ends the nurse's active assignment now; 404 when there is none.</summary>
        [HttpDelete("{id}/assignment")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
        public async Task<IActionResult> EndNurseAssignment([FromRoute] int id, CancellationToken cancellationToken)
        {
            var result = await _nurses.EndAssignmentAsync(id, cancellationToken);
            return result.Success ? NoContent() : FromResult(result);
        }
    }
}
