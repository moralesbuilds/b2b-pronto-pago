using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using ProntoPago.Backend.Entities;

#nullable disable

namespace ProntoPago.Backend.Data.Migrations
{
    /// <summary>
    /// Datos semilla de pagadores y facturas.
    /// </summary>
    public partial class SeedPayersAndInvoices : Migration
    {
        // InsertData/DeleteData usan nombres de columna de la base, no de propiedad: Payer.Code -> "Payer", Invoice.Code -> "Invoice".
        private static readonly string[] PayersColumns = ["Payer", "LimitQuota", "ReservedQuota", "UsedQuota"];
        private static readonly string[] InvoicesColumns = ["Payer", "SupplierId", "Invoice", "Amount", "DueDate", "Status"];

        private static readonly object[,] Payers = new object[,]
        {
            { "P-001", 50000m, 0m, 0m }
        };

        private static readonly object[,] Invoices = new object[,]
        {
            { "P-001", 1L, "INV-001", 10000m, new DateOnly(2026, 04, 16), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-002",  2500.50m, new DateOnly(2026, 04, 01), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-003",  1006.00m, new DateOnly(2026, 04, 01), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-004",   200.00m, new DateOnly(2026, 03, 12), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-005",  8000.00m, new DateOnly(2026, 03, 06), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-006",  5000.00m, new DateOnly(2026, 09, 30), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-007",  3000.00m, new DateOnly(2026, 05, 15), nameof(InvoiceStatus.NEGOTIATED) },
            { "P-001", 1L, "INV-008",  4200.00m, new DateOnly(2026, 05, 29), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-009", 12000.00m, new DateOnly(2026, 06, 10), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 2L, "INV-010",  7500.00m, new DateOnly(2026, 04, 20), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 2L, "INV-011", 30000.00m, new DateOnly(2026, 04, 15), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-012", 30000.00m, new DateOnly(2026, 04, 15), nameof(InvoiceStatus.AVAILABLE) },
            { "P-001", 1L, "INV-013",  1500.00m, new DateOnly(2026, 04, 10), nameof(InvoiceStatus.BLOCKED) },
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(table: "Payers", columns: PayersColumns, values: Payers);
            migrationBuilder.InsertData(table: "Invoices", columns: InvoicesColumns, values: Invoices);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Primero las facturas: referencian a Payers por FK.
            for (var i = 0; i < Invoices.GetLength(0); i++)
            {
                migrationBuilder.DeleteData(table: "Invoices", keyColumn: "Invoice", keyValue: Invoices[i, 2]);
            }

            for (var i = 0; i < Payers.GetLength(0); i++)
            {
                migrationBuilder.DeleteData(table: "Payers", keyColumn: "Payer", keyValue: Payers[i, 0]);
            }
        }
    }
}
