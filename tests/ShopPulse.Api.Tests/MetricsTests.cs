using System.Text.RegularExpressions;

namespace ShopPulse.Api.Tests;

/// <summary>Alerting métier (docs/34) : la jauge « stock bas » est exposée sur /metrics,
/// prête à être scrapée par Prometheus (règle LowStockProducts).</summary>
[Collection("api")]
public class MetricsTests(ApiFactory factory)
{
       [Fact]
       public async Task Metrics_ExposentLaJaugeDeStockBas()
       {
              var body = await factory.CreateClient().GetStringAsync("metrics");
              // La valeur n'est PAS affirmée à zéro : la collection partage la base —
              // des tests de commandes précédents peuvent avoir décrémenté des stocks
              // sous le seuil (c'est le comportement métier attendu de la jauge).
              // Le label otel_scope_name est optionnel dans le motif : présent chez
              // l'exportateur Prometheus OpenTelemetry, absent selon la version.
              Assert.Matches(Regex.Escape("shoppulse_low_stock_products") + @"(\{[^}]*\})? \d+", body);
       }
}
