using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCreditPurchaseOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "purchase_orders",
                schema: "billing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    credits = table.Column<int>(type: "integer", nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    payment_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    payment_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payment_resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fulfilled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    credit_ledger_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_orders", x => x.id);
                    table.CheckConstraint("purchase_order_currency_check", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("purchase_order_expiry_check", "payment_status <> 'Expired' OR payment_resolved_at >= expires_at");
                    table.CheckConstraint("purchase_order_fulfillment_check", "(fulfilled_at IS NULL AND credit_ledger_entry_id IS NULL) OR (fulfilled_at IS NOT NULL AND credit_ledger_entry_id IS NOT NULL AND payment_status = 'Succeeded' AND fulfilled_at >= payment_resolved_at AND fulfilled_at <= updated_at)");
                    table.CheckConstraint("purchase_order_identity_check", "user_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND package_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("purchase_order_payment_check", "payment_status NOT IN ('Succeeded', 'Failed', 'Cancelled') OR (payment_reference IS NOT NULL AND payment_resolved_at < expires_at)");
                    table.CheckConstraint("purchase_order_quantity_check", "credits > 0 AND amount_minor > 0");
                    table.CheckConstraint("purchase_order_resolution_check", "(payment_status = 'Pending' AND payment_resolved_at IS NULL) OR (payment_status <> 'Pending' AND payment_resolved_at IS NOT NULL AND payment_resolved_at >= created_at AND payment_resolved_at <= updated_at)");
                    table.CheckConstraint("purchase_order_status_check", "payment_status IN ('Pending', 'Succeeded', 'Failed', 'Cancelled', 'Expired')");
                    table.CheckConstraint("purchase_order_text_check", "length(btrim(package_name)) > 0 AND provider ~ '^[A-Za-z0-9_-]+$' AND (payment_reference IS NULL OR (length(btrim(payment_reference)) > 0 AND payment_reference = btrim(payment_reference) AND payment_reference !~ '[[:cntrl:]]'))");
                    table.CheckConstraint("purchase_order_times_check", "expires_at > created_at AND updated_at >= created_at");
                    table.ForeignKey(
                        name: "fk_purchase_orders_credit_ledger_credit_ledger_entry_id",
                        column: x => x.credit_ledger_entry_id,
                        principalSchema: "billing",
                        principalTable: "credit_ledger",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_orders_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_credit_ledger_entry_id",
                schema: "billing",
                table: "purchase_orders",
                column: "credit_ledger_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_user_id_created_at_id",
                schema: "billing",
                table: "purchase_orders",
                columns: new[] { "user_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_purchase_order_provider_reference",
                schema: "billing",
                table: "purchase_orders",
                columns: new[] { "provider", "payment_reference" },
                unique: true,
                filter: "payment_reference IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_purchase_order_user_request",
                schema: "billing",
                table: "purchase_orders",
                columns: new[] { "user_id", "request_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purchase_orders",
                schema: "billing");
        }
    }
}
