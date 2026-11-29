using Microsoft.EntityFrameworkCore;
using ShopPulse.Domain;

namespace ShopPulse.Infrastructure.Persistence;

/// <summary>Avis clients côté API : lecture publique paginée (agrégat sur tous
/// les avis + page demandée), soumission idempotente par (produit, utilisateur)
/// — une nouvelle soumission REMPLACE l'avis existant — et modération back-office.</summary>
public class EfReviewService(ShopPulseDbContext db)
{
       public const int DefaultPageSize = 5;
       public const int MaxPageSize = 50;

       /// <summary>Agrégat (sur TOUS les avis) + page demandée, du plus récent au
       /// plus ancien. Null si le produit n'existe pas (404 — convention catalogue).
       /// Limite corrigée (docs/36) : l'agrégat d'origine (docs/28) ne portait que
       /// sur les 50 avis les plus récents.</summary>
       public async Task<ProductReviews?> GetForProductAsync(
              int productId, int page = 1, int pageSize = DefaultPageSize, CancellationToken ct = default)
       {
              if (!await db.Products.AnyAsync(p => p.Id == productId, ct))
                     return null;

              page = Math.Max(1, page);
              pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

              // Agrégat en une requête GROUP BY sur tous les avis — pas de N+1,
              // pas de moyenne tronquée à la page ou au plafond d'antan.
              var totals = await db.Reviews.AsNoTracking()
                     .Where(r => r.ProductId == productId)
                     .GroupBy(_ => 1)
                     .Select(g => new { Count = g.Count(), Average = g.Average(r => r.Rating) })
                     .SingleOrDefaultAsync(ct);
              var rating = totals is null
                     ? new ProductRating(0, 0)
                     : new ProductRating(Math.Round(totals.Average, 1), totals.Count);

              var reviews = await db.Reviews.AsNoTracking()
                     .Where(r => r.ProductId == productId)
                     .OrderByDescending(r => r.CreatedAt)
                     .Skip((page - 1) * pageSize)
                     .Take(pageSize)
                     .ToListAsync(ct);
              return new ProductReviews(rating, [.. reviews.Select(r => r.ToDomain())],
                     page, pageSize, totals?.Count ?? 0);
       }

       /// <summary>Crée ou remplace l'avis de CE client sur CE produit (la contrainte
       /// d'unicité en base double la règle applicative). Null si le produit n'existe pas.</summary>
       public async Task<Review?> UpsertAsync(
              int productId, string userId, string authorName, int rating, string comment,
              CancellationToken ct = default)
       {
              if (!await db.Products.AnyAsync(p => p.Id == productId, ct))
                     return null;

              var entity = await db.Reviews
                     .FirstOrDefaultAsync(r => r.ProductId == productId && r.UserId == userId, ct);
              if (entity is null)
              {
                     entity = new ReviewEntity
                     {
                            ProductId = productId, UserId = userId, AuthorName = authorName,
                            Rating = rating, Comment = comment, CreatedAt = DateTimeOffset.UtcNow,
                     };
                     db.Reviews.Add(entity);
              }
              else
              {
                     entity.Rating = rating;
                     entity.Comment = comment;
                     entity.AuthorName = authorName;   // le nom d'affichage a pu changer
              }
              await db.SaveChangesAsync(ct);
              return entity.ToDomain();
       }

       /// <summary>Modération : les avis les plus récents, tous produits confondus.</summary>
       public async Task<IReadOnlyList<AdminReview>> GetRecentAsync(int take = 100, CancellationToken ct = default) =>
              await db.Reviews.AsNoTracking()
                     .OrderByDescending(r => r.CreatedAt)
                     .Take(take)
                     .Select(r => new AdminReview(r.Id, r.ProductId, r.Product!.Name,
                            r.AuthorName, r.Rating, r.Comment, r.CreatedAt))
                     .ToListAsync(ct);

       public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
       {
              var entity = await db.Reviews.FindAsync([id], ct);
              if (entity is null) return false;
              db.Reviews.Remove(entity);
              await db.SaveChangesAsync(ct);
              return true;
       }
}
