using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShopPulse.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPromoMinimumSubtotal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "MinimumSubtotal",
                table: "promo_codes",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
            // Pas de UpdateData : la colonne est neuve, null (= pas de seuil) est
            // la valeur par défaut des lignes semées. L'avertissement « perte de
            // données » du scaffolding est un faux positif (docs/37).
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinimumSubtotal",
                table: "promo_codes");
        }
    }
}
