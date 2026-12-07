using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Storefront.Api.Accounts;

/// <summary>Turns an <see cref="AccountException"/> thrown anywhere into a ProblemDetails response with its status.</summary>
public class AccountExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not AccountException e) return false; // let the default handler deal with it

        http.Response.StatusCode = e.Status;
        ProblemDetails details = e.Errors is null
            ? new ProblemDetails { Status = e.Status, Title = e.Message }
            : new ValidationProblemDetails(e.Errors) { Status = e.Status, Title = e.Message };
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = details });
    }
}
