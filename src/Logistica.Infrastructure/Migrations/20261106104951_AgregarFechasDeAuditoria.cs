using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Logistica.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgregarFechasDeAuditoria : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_creacion",
                table: "rutas",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_modificacion",
                table: "rutas",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_creacion",
                table: "repartidores",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_modificacion",
                table: "repartidores",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_creacion",
                table: "paradas_entrega",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_modificacion",
                table: "paradas_entrega",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_creacion",
                table: "paquetes_recibidos",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fecha_modificacion",
                table: "paquetes_recibidos",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "fecha_creacion",
                table: "rutas");

            migrationBuilder.DropColumn(
                name: "fecha_modificacion",
                table: "rutas");

            migrationBuilder.DropColumn(
                name: "fecha_creacion",
                table: "repartidores");

            migrationBuilder.DropColumn(
                name: "fecha_modificacion",
                table: "repartidores");

            migrationBuilder.DropColumn(
                name: "fecha_creacion",
                table: "paradas_entrega");

            migrationBuilder.DropColumn(
                name: "fecha_modificacion",
                table: "paradas_entrega");

            migrationBuilder.DropColumn(
                name: "fecha_creacion",
                table: "paquetes_recibidos");

            migrationBuilder.DropColumn(
                name: "fecha_modificacion",
                table: "paquetes_recibidos");
        }
    }
}
