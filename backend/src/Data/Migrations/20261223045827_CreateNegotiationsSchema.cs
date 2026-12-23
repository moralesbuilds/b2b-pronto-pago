using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ProntoPago.Backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class CreateNegotiationsSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Payers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Payer = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    LimitQuota = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    ReservedQuota = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    UsedQuota = table.Column<decimal>(type: "numeric(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payers", x => x.Id);
                    table.UniqueConstraint("AK_Payers_Payer", x => x.Payer);
                    table.CheckConstraint("CK_Payers_LimitQuota", "\"LimitQuota\" >= 0");
                    table.CheckConstraint("CK_Payers_QuotaWithinLimit", "\"ReservedQuota\" + \"UsedQuota\" <= \"LimitQuota\"");
                    table.CheckConstraint("CK_Payers_ReservedQuota", "\"ReservedQuota\" >= 0");
                    table.CheckConstraint("CK_Payers_UsedQuota", "\"UsedQuota\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Payer = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    SupplierId = table.Column<long>(type: "bigint", nullable: false),
                    Invoice = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.Id);
                    table.CheckConstraint("CK_Invoices_Status", "\"Status\" IN ('AVAILABLE', 'NEGOTIATED', 'BLOCKED')");
                    table.ForeignKey(
                        name: "FK_Invoices_Payers_Payer",
                        column: x => x.Payer,
                        principalTable: "Payers",
                        principalColumn: "Payer",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoices_Users_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Negotiations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Payer = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    SupplierId = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ValueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalDiscount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCommission = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalNet = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    QuotedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Negotiations", x => x.Id);
                    table.CheckConstraint("CK_Negotiations_Status", "\"Status\" IN ('QUOTED', 'CONFIRMED', 'DISBURSING', 'DISBURSED', 'DISBURSEMENT_FAILED', 'CANCELLED', 'CLOSED', 'EXPIRED')");
                    table.CheckConstraint("CK_Negotiations_TotalNet", "\"TotalNet\" = \"TotalAmount\" - \"TotalDiscount\" - \"TotalCommission\"");
                    table.CheckConstraint("CK_Negotiations_TotalNet_Positive", "\"TotalNet\" > 0");
                    table.ForeignKey(
                        name: "FK_Negotiations_Payers_Payer",
                        column: x => x.Payer,
                        principalTable: "Payers",
                        principalColumn: "Payer",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Negotiations_Users_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NegotiationEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NegotiationId = table.Column<long>(type: "bigint", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    FromStatus = table.Column<string>(type: "text", nullable: false),
                    ToStatus = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<string>(type: "text", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NegotiationEvents", x => x.Id);
                    table.CheckConstraint("CK_NegotiationEvents_EventType", "\"EventType\" IN ('STATUS_CHANGED', 'PAYMENT_ATTEMPTED', 'PAYMENT_TRANSIENT_ERROR', 'PAYMENT_RESULT_UNKNOWN', 'PAYMENT_STATUS_CHECKED')");
                    table.CheckConstraint("CK_NegotiationEvents_FromStatus", "\"FromStatus\" IN ('QUOTED', 'CONFIRMED', 'DISBURSING', 'DISBURSED', 'DISBURSEMENT_FAILED', 'CANCELLED', 'CLOSED', 'EXPIRED')");
                    table.CheckConstraint("CK_NegotiationEvents_ToStatus", "\"ToStatus\" IN ('QUOTED', 'CONFIRMED', 'DISBURSING', 'DISBURSED', 'DISBURSEMENT_FAILED', 'CANCELLED', 'CLOSED', 'EXPIRED')");
                    table.ForeignKey(
                        name: "FK_NegotiationEvents_Negotiations_NegotiationId",
                        column: x => x.NegotiationId,
                        principalTable: "Negotiations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NegotiationInvoices",
                columns: table => new
                {
                    NegotiationId = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TermDays = table.Column<int>(type: "integer", nullable: false),
                    AnnualRate = table.Column<decimal>(type: "numeric(9,6)", nullable: false),
                    Discount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Commission = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Net = table.Column<decimal>(type: "numeric(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NegotiationInvoices", x => new { x.NegotiationId, x.InvoiceId });
                    table.ForeignKey(
                        name: "FK_NegotiationInvoices_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NegotiationInvoices_Negotiations_NegotiationId",
                        column: x => x.NegotiationId,
                        principalTable: "Negotiations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Invoice",
                table: "Invoices",
                column: "Invoice",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Payer",
                table: "Invoices",
                column: "Payer");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_SupplierId",
                table: "Invoices",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_NegotiationEvents_NegotiationId",
                table: "NegotiationEvents",
                column: "NegotiationId");

            migrationBuilder.CreateIndex(
                name: "IX_NegotiationInvoices_InvoiceId",
                table: "NegotiationInvoices",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Negotiations_Payer",
                table: "Negotiations",
                column: "Payer");

            migrationBuilder.CreateIndex(
                name: "IX_Negotiations_SupplierId",
                table: "Negotiations",
                column: "SupplierId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NegotiationEvents");

            migrationBuilder.DropTable(
                name: "NegotiationInvoices");

            migrationBuilder.DropTable(
                name: "Invoices");

            migrationBuilder.DropTable(
                name: "Negotiations");

            migrationBuilder.DropTable(
                name: "Payers");
        }
    }
}
