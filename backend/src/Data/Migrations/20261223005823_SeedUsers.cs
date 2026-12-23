using Microsoft.EntityFrameworkCore.Migrations;

namespace ProntoPago.Backend.Data.Migrations
{
    /// <summary>
    /// Datos semilla de usuarios.
    /// </summary>
    public partial class SeedUsers : Migration
    {
        private static readonly string[] Columns = ["Provider", "Name", "Username", "Role"];

        private static readonly object?[,] Users = new object?[,]
        {
            { "S-001", "Proveedor Andino Demo S.A.", "proveedor1@demo.test", "SUPPLIER" },
            { "S-002", "Distribuciones Litoral Demo Cía. Ltda.", "proveedor2@demo.test", "SUPPLIER"},
            { null,    "Operador del banco", "operador@demo.test", "OPERATOR" },
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (Users.Length == 0)
                return;

            migrationBuilder.InsertData(table: "Users", columns: Columns, values: Users);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            for (var i = 0; i < Users.GetLength(0); i++)
            {
                migrationBuilder.DeleteData(table: "Users", keyColumn: "Username", keyValue: Users[i, 2]);
            }
        }
    }
}
