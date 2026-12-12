using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Logistica.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OutboxTopeDeIntentos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_procesado_en",
                table: "outbox_messages");

            migrationBuilder.AddColumn<DateTime>(
                name: "fallido_en",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "intentos",
                table: "outbox_messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ultimo_error",
                table: "outbox_messages",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_procesado_en_fallido_en_ocurrido_en",
                table: "outbox_messages",
                columns: new[] { "procesado_en", "fallido_en", "ocurrido_en" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_procesado_en_fallido_en_ocurrido_en",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "fallido_en",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "intentos",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "ultimo_error",
                table: "outbox_messages");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_procesado_en",
                table: "outbox_messages",
                column: "procesado_en");
        }
    }
}
