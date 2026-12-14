using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SaasPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUsuariosDuenoActivoUnico : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ux_usuarios_dueno_activo",
                table: "Usuarios",
                column: "ComercioId",
                unique: true,
                filter: "\"Rol\" = 'Dueño' AND \"Activo\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_usuarios_dueno_activo",
                table: "Usuarios");
        }
    }
}
