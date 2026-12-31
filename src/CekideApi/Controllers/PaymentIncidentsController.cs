using CekideApi.Application.Payments;
using CekideApi.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CekideApi.Controllers;

[ApiController]
[Route("api/gym/payment-incidents")]
[Authorize(Policy = Policies.OwnerOnly)]
public sealed class PaymentIncidentsController(PaymentIncidentService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PaymentIncidentListResponse>> List(
        [FromQuery] string? status,
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default) =>
        Ok(await service.ListAsync(status, cursor, pageSize, cancellationToken));

    [HttpPost("{id:guid}/resolve")]
    public async Task<ActionResult<PaymentIncidentDto>> Resolve(
        Guid id, PaymentIncidentResolveRequest request, CancellationToken cancellationToken) =>
        Ok(await service.ResolveAsync(
            id, User.GetSubject() ?? "owner", request.Note ?? string.Empty, cancellationToken));

    [HttpPost("{id:guid}/verify")]
    public async Task<ActionResult<PaymentVerificationResponse>> Verify(
        Guid id, PaymentIncidentVerifyRequest request, CancellationToken cancellationToken) =>
        Ok(await service.VerifyAsync(
            id, User.GetSubject() ?? "owner", request, cancellationToken));
}
