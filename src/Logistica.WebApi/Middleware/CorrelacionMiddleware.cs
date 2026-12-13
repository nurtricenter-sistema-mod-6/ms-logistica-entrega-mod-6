using Logistica.Infrastructure.Correlacion;

namespace Logistica.WebApi.Middleware;

// H3: first in the pipeline, before ExceptionHandlingMiddleware. Takes X-Correlation-Id (or a
// new one if it is missing or invalid; the request is never rejected), sets it as the ambient
// context for everything below (outbox rows included), adds it to the log scope and returns it
// on every response, errors included.
public sealed class CorrelacionMiddleware(RequestDelegate next, ILogger<CorrelacionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var id = ContextoDeCorrelacion.ValidoONuevo(context.Request.Headers[ContextoDeCorrelacion.Cabecera].FirstOrDefault());

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[ContextoDeCorrelacion.Cabecera] = id;
            return Task.CompletedTask;
        });

        using (ContextoDeCorrelacion.Establecer(id))
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            await next(context);
        }
    }
}
