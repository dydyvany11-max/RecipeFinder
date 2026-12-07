using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;

public sealed class DatabaseExceptionHandler(ILogger<DatabaseExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not (MongoException or TimeoutException)) return false;
        logger.LogWarning("Database dependency unavailable: {ExceptionType}", exception.GetType().Name);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new ProblemDetails {
            Status = 503, Title = "Database unavailable", Extensions = { ["traceId"] = context.TraceIdentifier }
        }, ct);
        return true;
    }
}
