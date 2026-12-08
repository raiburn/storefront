using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Storefront.Api.Common;

/// <summary>
/// A business rule said no. Services throw it with the HTTP status it means (404, 409…); the handler below
/// turns it into a ProblemDetails response, so services never need to know about HTTP responses.
/// Each feature derives its own (AccountException, InventoryException) so logs say where it came from.
/// </summary>
public abstract class AppException(int status, string message, IDictionary<string, string[]>? errors = null) : Exception(message)
{
    public int Status { get; } = status;
    public IDictionary<string, string[]>? Errors { get; } = errors;
}

/// <summary>Turns an <see cref="AppException"/> thrown anywhere into a ProblemDetails response with its status.</summary>
public class AppExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not AppException e) return false; // let the default handler deal with it

        http.Response.StatusCode = e.Status;
        ProblemDetails details = e.Errors is null
            ? new ProblemDetails { Status = e.Status, Title = e.Message }
            : new ValidationProblemDetails(e.Errors) { Status = e.Status, Title = e.Message };
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = details });
    }
}
