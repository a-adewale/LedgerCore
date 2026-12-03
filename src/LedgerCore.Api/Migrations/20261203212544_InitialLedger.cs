using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LedgerCore.Api.Migrations
{
    /// <inheritdoc />
    public partial class InitialLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TraceId = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Members",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Members", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Notices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Reconciliations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Report = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reconciliations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Balance = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Accounts", x => x.Id);
                    table.CheckConstraint("customer_balance", "(\"OwnerId\" IS NULL OR \"Balance\" >= 0) AND \"Balance\" BETWEEN -9000000000000000 AND 9000000000000000");
                    table.ForeignKey(
                        name: "FK_Accounts_Members_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Members",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    FromId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Memo = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReviewerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApproverId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Id);
                    table.CheckConstraint("valid_payment", "(\"Amount\" BETWEEN 1 AND 9000000000000000 AND \"FromId\" <> \"ToId\")");
                    table.ForeignKey(
                        name: "FK_Payments_Accounts_FromId",
                        column: x => x.FromId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Accounts_ToId",
                        column: x => x.ToId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Members_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Members_ApproverId",
                        column: x => x.ApproverId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Members_ReviewerId",
                        column: x => x.ReviewerId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Journals",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DebitAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreditAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Journals", x => x.PaymentId);
                    table.CheckConstraint("balanced_pair", "(\"Amount\" BETWEEN 1 AND 9000000000000000 AND \"DebitAccountId\" <> \"CreditAccountId\")");
                    table.ForeignKey(
                        name: "FK_Journals_Accounts_CreditAccountId",
                        column: x => x.CreditAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Journals_Accounts_DebitAccountId",
                        column: x => x.DebitAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Journals_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_OwnerId",
                table: "Accounts",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Journals_CreditAccountId",
                table: "Journals",
                column: "CreditAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Journals_DebitAccountId",
                table: "Journals",
                column: "DebitAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Members_Subject",
                table: "Members",
                column: "Subject",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notices_MemberId_Id",
                table: "Notices",
                columns: new[] { "MemberId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ActorId_RequestKey",
                table: "Payments",
                columns: new[] { "ActorId", "RequestKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ApproverId",
                table: "Payments",
                column: "ApproverId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_FromId",
                table: "Payments",
                column: "FromId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_PostedAt",
                table: "Payments",
                column: "PostedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ReviewerId",
                table: "Payments",
                column: "ReviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_State_DueAt",
                table: "Payments",
                columns: new[] { "State", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ToId",
                table: "Payments",
                column: "ToId");

            migrationBuilder.Sql("""
                CREATE FUNCTION ledger_reject_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Ledger journal and audit records are append-only' USING ERRCODE = '23514';
                END $$;

                CREATE TRIGGER journals_append_only BEFORE UPDATE OR DELETE ON "Journals"
                    FOR EACH ROW EXECUTE FUNCTION ledger_reject_mutation();
                CREATE TRIGGER audit_append_only BEFORE UPDATE OR DELETE ON "AuditEvents"
                    FOR EACH ROW EXECUTE FUNCTION ledger_reject_mutation();

                CREATE FUNCTION ledger_apply_journal() RETURNS trigger
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    PERFORM a."Id" FROM public."Accounts" a
                        WHERE a."Id" IN (NEW."DebitAccountId", NEW."CreditAccountId")
                        ORDER BY a."Id" FOR NO KEY UPDATE;
                    UPDATE public."Accounts" SET "Balance" = "Balance" - NEW."Amount"
                        WHERE "Id" = NEW."DebitAccountId";
                    UPDATE public."Accounts" SET "Balance" = "Balance" + NEW."Amount"
                        WHERE "Id" = NEW."CreditAccountId";
                    RETURN NULL;
                END $$;
                REVOKE EXECUTE ON FUNCTION ledger_apply_journal() FROM PUBLIC;
                CREATE TRIGGER journal_applies_balance AFTER INSERT ON "Journals"
                    FOR EACH ROW EXECUTE FUNCTION ledger_apply_journal();

                CREATE FUNCTION ledger_validate_posting() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    payment_id uuid;
                    payment "Payments"%ROWTYPE;
                    journal "Journals"%ROWTYPE;
                BEGIN
                    IF TG_TABLE_NAME = 'Payments' THEN payment_id := NEW."Id";
                    ELSE payment_id := NEW."PaymentId";
                    END IF;
                    SELECT * INTO payment FROM "Payments" WHERE "Id" = payment_id;
                    IF NOT FOUND THEN RETURN NULL; END IF;
                    SELECT * INTO journal FROM "Journals" WHERE "PaymentId" = payment_id;
                    IF (payment."State" = 'Posted') IS DISTINCT FROM (journal."PaymentId" IS NOT NULL)
                        OR (payment."State" = 'Posted') IS DISTINCT FROM (payment."PostedAt" IS NOT NULL)
                        OR journal."DebitAccountId" <> payment."FromId"
                        OR journal."CreditAccountId" <> payment."ToId"
                        OR journal."Amount" <> payment."Amount" THEN
                        RAISE EXCEPTION 'Payment and journal are inconsistent' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END $$;

                CREATE CONSTRAINT TRIGGER payments_consistent AFTER INSERT OR UPDATE ON "Payments"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ledger_validate_posting();
                CREATE CONSTRAINT TRIGGER journals_consistent AFTER INSERT ON "Journals"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ledger_validate_posting();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEvents");

            migrationBuilder.DropTable(
                name: "Journals");

            migrationBuilder.DropTable(
                name: "Notices");

            migrationBuilder.DropTable(
                name: "Reconciliations");

            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropTable(
                name: "Accounts");

            migrationBuilder.DropTable(
                name: "Members");

            migrationBuilder.Sql("""
                DROP FUNCTION ledger_validate_posting();
                DROP FUNCTION ledger_apply_journal();
                DROP FUNCTION ledger_reject_mutation();
                """);
        }
    }
}
