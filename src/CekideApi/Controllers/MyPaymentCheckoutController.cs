using CekideApi.Application.Payments;
using CekideApi.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CekideApi.Controllers;

[ApiController]
[Route("api/gym/me/payments/monthly/{period}/checkout")]
[Authorize(Policy = Policies.StudentOnly)]
public sealed class MyPaymentCheckoutController(MonthlyCheckoutService checkout) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<MonthlyCheckoutResponse>> Start(
        string period, CancellationToken cancellationToken)
    {
        var result = await checkout.StartAsync(
            User.GetSubject(),
            User.GetEmail(),
            Request.GetBearerToken(),
            period,
            cancellationToken);
        return StatusCode(result.StatusCode, result.Response);
    }

    [HttpGet]
    public async Task<ActionResult<MonthlyCheckoutResponse>> Get(
        string period, CancellationToken cancellationToken) =>
        Ok(await checkout.GetAsync(User.GetSubject(), User.GetEmail(), period, cancellationToken));
}
