using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using Logistica.Application.PaquetesRecibidos;
using Logistica.Infrastructure;
using Logistica.Infrastructure.Persistence;
using Logistica.WebApi.Middleware;
using Logistica.WebApi.Salud;
using Logistica.WebApi.ServiceDiscovery;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddLogisticaInfrastructure(builder.Configuration);
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
    typeof(Program).Assembly,
    typeof(ProcesarPaquetesListosCommand).Assembly,
    typeof(LogisticaDbContext).Assembly));

// Seguridad (S2, S6): el token lo emite el API Gateway (POST /auth/login) y aqui se vuelve
// a validar con el mismo secreto, issuer y audience, para que nadie se salte el Gateway
// llamando directo a este puerto. El rol viaja en el claim "rol".
var jwt = builder.Configuration.GetSection("Jwt");
var jwtSecret = jwt["Secret"]
    ?? throw new InvalidOperationException("Falta configurar Jwt:Secret (variable de entorno Jwt__Secret).");

// S6: las credenciales del broker salen del .env (RabbitMq__UserName / RabbitMq__Password), sin valor
// por defecto. Con RabbitMq:Habilitado=false (tests, sin broker) no se exigen.
if (builder.Configuration.GetValue("RabbitMq:Habilitado", true))
{
    foreach (var clave in new[] { "RabbitMq:UserName", "RabbitMq:Password" })
        if (string.IsNullOrWhiteSpace(builder.Configuration[clave]))
            throw new InvalidOperationException($"Falta configurar {clave} (variable de entorno {clave.Replace(":", "__")}).");
}
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt["Issuer"],
            ValidAudience = jwt["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            RoleClaimType = "rol",
            NameClaimType = "name",
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // §11.9 (D2, D2.1): 401 and 403 also answer {codigo, mensaje} with the common catalog.
        options.Events = new JwtBearerEvents
        {
            // S8: a token with more than one rol keeps none, so every
            // endpoint with roles answers 403, the same as the gateway.
            OnTokenValidated = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identidad)
                {
                    var roles = identidad.FindAll("rol").ToList();
                    if (roles.Count > 1)
                        roles.ForEach(identidad.RemoveClaim);
                }
                return Task.CompletedTask;
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                await RespuestasDeError.EscribirAsync(context.Response, ErroresGenericos.NoAutenticado);
            },
            OnForbidden = context => RespuestasDeError.EscribirAsync(context.Response, ErroresGenericos.AccesoDenegado),
        };
    });

// §11.9 (D2, D2.1): a body, query or route value that does not bind answers 400 {codigo, mensaje}.
// A malformed route or query id is ID_INVALIDO (no :guid constraints, so it is never a 404);
// a body field is SOLICITUD_INVALIDA.
// SuppressMapClientErrors: the framework 4xx without a body (415) are written by
// UseStatusCodePages with the common catalog, not as a ProblemDetails.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
{
    options.SuppressMapClientErrors = true;
    options.InvalidModelStateResponseFactory = context =>
    {
        var claves = context.ModelState.Where(e => e.Value?.Errors.Count > 0).Select(e => e.Key).ToList();
        var idMalFormado = claves.FirstOrDefault(clave => context.ActionDescriptor.Parameters
            .Any(p => p.Name == clave && (p.ParameterType == typeof(Guid) || p.ParameterType == typeof(Guid?))));
        if (idMalFormado is not null)
            return RespuestasDeError.ComoResultado(ErroresGenericos.IdInvalido(idMalFormado));

        // The JSON reader reports the field as "$.campo"; it is preferred over the parameter key.
        var campo = claves.FirstOrDefault(c => c.StartsWith("$.", StringComparison.Ordinal))?[2..]
            ?? claves.FirstOrDefault(c => c != "$" && !c.StartsWith('$'));
        return RespuestasDeError.ComoResultado(string.IsNullOrEmpty(campo)
            ? ErroresGenericos.SolicitudInvalida
            : ErroresGenericos.CampoInvalido(campo));
    };
});
// S8: every endpoint requires authentication unless it is declared anonymous
// (only /health).
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Service Discovery: se registra en Consul con health check a GET /health.
// H2: the database and the broker, with the common RespuestaSalud JSON.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<LogisticaDbContext>(RespuestaSalud.BaseDeDatos)
    .AddCheck<RabbitMqHealthCheck>(RespuestaSalud.Broker, timeout: TimeSpan.FromSeconds(3));
builder.Services.RegisterServiceToServiceDiscovery(builder.Configuration);

var app = builder.Build();

// H3: first in the pipeline (before Swagger and ExceptionHandlingMiddleware), so every response,
// errors included, carries X-Correlation-Id and every log line below it has it in scope.
app.UseMiddleware<CorrelacionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Migraciones automaticas en Development. En Docker (Production) se
// activan con Database:MigrarAlArrancar.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Database:MigrarAlArrancar", false))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
    db.Database.Migrate();
}

// §11.9 (D2): right after the correlation, so every failure below it answers {codigo, mensaje}.
app.UseMiddleware<ExceptionHandlingMiddleware>();

// §11.9 (D2, D2.1): an error produced by the framework without a body (path that does not
// exist, method not allowed, content type) also answers {codigo, mensaje} from the catalog.
app.UseStatusCodePages(context =>
{
    var response = context.HttpContext.Response;
    var error = ErroresGenericos.PorStatus(response.StatusCode);
    return RespuestasDeError.EscribirAsync(response, response.StatusCode, error.Codigo, error.Mensaje);
});

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = RespuestaSalud.EscribirAsync })
    .AllowAnonymous();
app.MapControllers();

app.Run();

public partial class Program { }
