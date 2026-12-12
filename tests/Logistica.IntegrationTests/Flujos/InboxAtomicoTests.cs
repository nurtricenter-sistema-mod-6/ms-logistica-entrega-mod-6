using System.Text.Json.Nodes;
using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// M5: the inbox mark and the handler effect are one
// transaction. A handler that writes and then fails must leave no trace, so the redelivery
// can apply the effect from scratch.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F4-InboxAtomico")]
public sealed class InboxAtomicoTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private const string RoutingKeyQueFalla = "test.escribe_y_falla";
    private const string RoutingKeyQueViolaUnaRegla = "test.viola_una_regla";
    private static readonly DateOnly FechaEntrega = new(2025, 6, 15);

    private readonly WebApplicationFactory<Program> _factory;

    public InboxAtomicoTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<IManejadorEventoIntegracion, ManejadorQueEscribeYFalla>();
            services.AddScoped<IManejadorEventoIntegracion, ManejadorQueViolaUnaRegla>();
        }));
    }

    [Fact]
    public async Task Procesar_manejador_que_escribe_y_falla_no_deja_efecto_ni_marca_de_inbox()
    {
        // Arrange
        var paqueteId = Guid.Parse("8b0f1d36-0c55-4a3e-9d0b-1f1a7f6b2a01");
        var json = PrecondicionHelper.PaquetesListosJson(
            paqueteId, Guid.Parse("5a7c9f00-0000-4000-8000-000000000001"),
            Guid.Parse("5a7c9f00-0000-4000-8000-000000000002"), FechaEntrega);
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var resultado = await procesador.ProcesarAsync(RoutingKeyQueFalla, "msg-falla-1", json, redelivered: false, CancellationToken.None);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Reintentar, resultado);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        Assert.False(await db.PaquetesRecibidos.AnyAsync(p => p.PaqueteId == paqueteId));
        Assert.False(await db.EventosProcesados.AnyAsync(e => e.MessageId == "msg-falla-1"));
    }

    [Fact]
    public async Task Procesar_mensaje_valido_dos_veces_aplica_el_efecto_una_vez_y_marca_el_inbox()
    {
        // Arrange
        var paqueteId = Guid.Parse("8b0f1d36-0c55-4a3e-9d0b-1f1a7f6b2a02");
        var json = PrecondicionHelper.PaquetesListosJson(
            paqueteId, Guid.Parse("5a7c9f00-0000-4000-8000-000000000003"),
            Guid.Parse("5a7c9f00-0000-4000-8000-000000000004"), FechaEntrega);
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var primero = await procesador.ProcesarAsync("paquetes.listos", "msg-ok-1", json, redelivered: false, CancellationToken.None);
        var segundo = await procesador.ProcesarAsync("paquetes.listos", "msg-ok-1", json, redelivered: true, CancellationToken.None);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, primero);
        Assert.Equal(ResultadoProcesamiento.Duplicado, segundo);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        Assert.Equal(1, await db.PaquetesRecibidos.CountAsync(p => p.PaqueteId == paqueteId));
        Assert.Equal(1, await db.EventosProcesados.CountAsync(e => e.MessageId == "msg-ok-1"));
    }

    [Fact]
    public async Task Procesar_un_evento_que_repite_el_paqueteId_guarda_un_solo_paquete_I12()
    {
        // Arrange — nothing is saved until the UnitOfWork commits, so I12 must also see the
        // package the same event already added
        var paqueteId = Guid.Parse("8b0f1d36-0c55-4a3e-9d0b-1f1a7f6b2a05");
        var evento = JsonNode.Parse(PrecondicionHelper.PaquetesListosJson(
            paqueteId, Guid.Parse("5a7c9f00-0000-4000-8000-000000000009"),
            Guid.Parse("5a7c9f00-0000-4000-8000-000000000010"), FechaEntrega))!;
        var paquetes = evento["paquetes"]!.AsArray();
        paquetes.Add(paquetes[0]!.DeepClone());
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var resultado = await procesador.ProcesarAsync("paquetes.listos", "msg-repetido-1", evento.ToJsonString(), redelivered: false, CancellationToken.None);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, resultado);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        Assert.Equal(1, await db.PaquetesRecibidos.CountAsync(p => p.PaqueteId == paqueteId)); // I12
    }

    [Fact]
    public async Task Procesar_payload_que_no_cumple_el_contrato_va_a_la_DLQ_sin_marca_de_inbox()
    {
        // Arrange
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var resultado = await procesador.ProcesarAsync("paquetes.listos", "msg-roto-1", "{ no es json", redelivered: false, CancellationToken.None);

        // Assert
        Assert.Equal(ResultadoProcesamiento.AlDeadLetter, resultado);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        Assert.False(await db.EventosProcesados.AnyAsync(e => e.MessageId == "msg-roto-1"));
    }

    [Fact]
    public async Task Procesar_payload_que_viola_una_regla_de_dominio_va_directo_a_la_DLQ_sin_reintento()
    {
        // Arrange: a DomainException is a contract violation, not a transient failure (M3)
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var resultado = await procesador.ProcesarAsync(RoutingKeyQueViolaUnaRegla, "msg-regla-1", "{}", redelivered: false, CancellationToken.None);

        // Assert
        Assert.Equal(ResultadoProcesamiento.AlDeadLetter, resultado);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        Assert.False(await db.EventosProcesados.AnyAsync(e => e.MessageId == "msg-regla-1"));
    }

    // Applies the real paquetes.listos effect (saved by its UnitOfWork) and then fails, like a
    // handler whose second step hits a transient error.
    private sealed class ManejadorQueEscribeYFalla(IServiceProvider services) : IManejadorEventoIntegracion
    {
        public string RoutingKey => RoutingKeyQueFalla;

        public async Task ManejarAsync(string payloadJson, CancellationToken ct)
        {
            var real = services.GetServices<IManejadorEventoIntegracion>().Single(m => m.RoutingKey == "paquetes.listos");
            await real.ManejarAsync(payloadJson, ct);
            throw new InvalidOperationException("Fallo transitorio simulado despues de escribir.");
        }
    }

    // Rejects the payload with a business rule, like ProcesarPaquetesListosCommandHandler (I14).
    private sealed class ManejadorQueViolaUnaRegla : IManejadorEventoIntegracion
    {
        public string RoutingKey => RoutingKeyQueViolaUnaRegla;

        public Task ManejarAsync(string payloadJson, CancellationToken ct) =>
            throw new DomainException(new Error("REGLA_SIMULADA", "Regla de negocio simulada.", ErrorType.Validation));
    }
}
