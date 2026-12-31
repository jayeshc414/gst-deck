using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GstDeck.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSales : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Cess",
                table: "Filings",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Cgst",
                table: "Filings",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Igst",
                table: "Filings",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "Filings",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "Sgst",
                table: "Filings",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LargeTurnover",
                table: "Clients",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MakesEInvoices",
                table: "Clients",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SalesMapping",
                table: "Clients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TallyNames",
                table: "Clients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "Month",
                table: "Batches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SalesAnswers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ClientId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Value = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    DecidedBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesAnswers_Clients_ClientId",
                        column: x => x.ClientId,
                        principalTable: "Clients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesFixes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    DocKey = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Field = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    From = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    To = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Remark = table.Column<string>(type: "TEXT", nullable: false),
                    Document = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    By = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesFixes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesFixes_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesReturns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Return = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Month = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    DataReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    NoSalesNote = table.Column<string>(type: "TEXT", nullable: false),
                    BooksJson = table.Column<string>(type: "TEXT", nullable: true),
                    NoBooksNote = table.Column<string>(type: "TEXT", nullable: false),
                    IssuedJson = table.Column<string>(type: "TEXT", nullable: true),
                    CheckedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RulesVersion = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    SubmittedById = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                    SubmittedBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReviewedBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReviewNote = table.Column<string>(type: "TEXT", nullable: false),
                    Packed = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesReturns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesReturns_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesRows",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    BatchId = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Side = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    NumberKey = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ReportedIn = table.Column<int>(type: "INTEGER", nullable: true),
                    SourceRow = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceKey = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Copy = table.Column<int>(type: "INTEGER", nullable: false),
                    Doc = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    BuyerName = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    BuyerGstin = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Number = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Value = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    PlaceOfSupply = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    PlaceWorkedOut = table.Column<bool>(type: "INTEGER", nullable: false),
                    Supply = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ReverseCharge = table.Column<bool>(type: "INTEGER", nullable: false),
                    EcomGstin = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Rate = table.Column<decimal>(type: "TEXT", precision: 9, scale: 3, nullable: true),
                    Taxable = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Igst = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Cgst = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Sgst = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Cess = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    TaxFromRate = table.Column<bool>(type: "INTEGER", nullable: false),
                    Hsn = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Item = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Quantity = table.Column<decimal>(type: "TEXT", precision: 18, scale: 4, nullable: false),
                    PortCode = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ShippingBillNo = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ShippingBillDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    OriginalNo = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    OriginalDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    OriginalLarge = table.Column<bool>(type: "INTEGER", nullable: true),
                    Irn = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    EInvoice = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Voucher = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Ledgers = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesRows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesRows_Batches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "Batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesFindings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SalesReturnId = table.Column<int>(type: "INTEGER", nullable: false),
                    Docs = table.Column<string>(type: "TEXT", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    Party = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Gstin = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    DocNo = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Decision = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Remark = table.Column<string>(type: "TEXT", nullable: false),
                    DecidedBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReviewerRemark = table.Column<string>(type: "TEXT", nullable: false),
                    ReviewerRemarkBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Gone = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesFindings_SalesReturns_SalesReturnId",
                        column: x => x.SalesReturnId,
                        principalTable: "SalesReturns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesAnswers_ClientId_Kind",
                table: "SalesAnswers",
                columns: new[] { "ClientId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesFindings_SalesReturnId",
                table: "SalesFindings",
                column: "SalesReturnId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesFixes_WorkspaceId",
                table: "SalesFixes",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_WorkspaceId_Return_Month",
                table: "SalesReturns",
                columns: new[] { "WorkspaceId", "Return", "Month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesRows_BatchId",
                table: "SalesRows",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesRows_NumberKey",
                table: "SalesRows",
                column: "NumberKey");

            migrationBuilder.CreateIndex(
                name: "IX_SalesRows_WorkspaceId_Side",
                table: "SalesRows",
                columns: new[] { "WorkspaceId", "Side" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SalesAnswers");

            migrationBuilder.DropTable(
                name: "SalesFindings");

            migrationBuilder.DropTable(
                name: "SalesFixes");

            migrationBuilder.DropTable(
                name: "SalesRows");

            migrationBuilder.DropTable(
                name: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "Cess",
                table: "Filings");

            migrationBuilder.DropColumn(
                name: "Cgst",
                table: "Filings");

            migrationBuilder.DropColumn(
                name: "Igst",
                table: "Filings");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "Filings");

            migrationBuilder.DropColumn(
                name: "Sgst",
                table: "Filings");

            migrationBuilder.DropColumn(
                name: "LargeTurnover",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "MakesEInvoices",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "SalesMapping",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "TallyNames",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "Month",
                table: "Batches");
        }
    }
}
