using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Logistica.Application.PaquetesRecibidos;
using Logistica.Infrastructure;
using Logistica.Infrastructure.Persistence;
using Logistica.WebApi.Middleware;
using Logistica.WebApi.ServiceDiscovery;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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

// Seguridad (Modulo 5): el token lo emite el API Gateway (POST /auth/login) y aqui se vuelve
// a validar con el mismo secreto, issuer y audience, para que nadie se salte el Gateway
// llamando directo a este puerto. El rol viaja en el claim "rol".
var jwt = builder.Configuration.GetSection("Jwt");
var jwtSecret = jwt["Secret"]
    ?? throw new InvalidOperationException("Falta configurar Jwt:Secret (variable de entorno Jwt__Secret).");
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
        // §11.9 (S19): 401 and 403 also answer {codigo, mensaje}.
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                context.HandleResponse();
                await RespuestasDeError.EscribirAsync(context.Response, StatusCodes.Status401Unauthorized,
                    "NO_AUTENTICADO", "Se requiere un token valido emitido por el API Gateway");
            },
            OnForbidden = context => RespuestasDeError.EscribirAsync(context.Response, StatusCodes.Status403Forbidden,
                "ACCESO_DENEGADO", "El rol del usuario no permite esta operacion"),
        };
    });

// §11.9 (S19, S27): a body, query or route value that does not bind answers 400 {codigo, mensaje}.
// A malformed route or query id is ID_INVALIDO (T31: no :guid constraints, so it is never a 404);
// a body field is SOLICITUD_INVALIDA.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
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
    });
builder.Services.AddAuthorization();

// Service Discovery: se registra en Consul con health check a GET /health.
builder.Services.AddHealthChecks().AddDbContextCheck<LogisticaDbContext>();
builder.Services.RegisterServiceToServiceDiscovery(builder.Configuration);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// §12.12 del maestro: migraciones automaticas en Development. En Docker (Production) se
// activan con Database:MigrarAlArrancar.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Database:MigrarAlArrancar", false))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
    db.Database.Migrate();
}

// §11.9 (S19): first in the pipeline, so every failure below it answers {codigo, mensaje}.
app.UseMiddleware<ExceptionHandlingMiddleware>();

// §11.9 (S19): an error produced by the framework without a body (unmatched route, method not
// allowed) also answers {codigo, mensaje}.
app.UseStatusCodePages(async context =>
{
    var response = context.HttpContext.Response;
    var (codigo, mensaje) = response.StatusCode switch
    {
        StatusCodes.Status404NotFound => ("RECURSO_NO_ENCONTRADO", "El recurso solicitado no existe"),
        StatusCodes.Status405MethodNotAllowed => ("METODO_NO_PERMITIDO", "El metodo HTTP no esta permitido en este recurso"),
        StatusCodes.Status415UnsupportedMediaType => ("SOLICITUD_INVALIDA", "El tipo de contenido de la solicitud no es valido"),
        _ => ("SOLICITUD_INVALIDA", "La solicitud no es valida"),
    };
    await RespuestasDeError.EscribirAsync(response, response.StatusCode, codigo, mensaje);
});

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public partial class Program { }
