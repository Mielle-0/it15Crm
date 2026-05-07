using Microsoft.AspNetCore.Mvc;
using AmazonReviewsCRM.Data;
using AmazonReviewsCRM.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Linq;
using System;
using System.Threading.Tasks;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageGames")] // Ensure the user has the Developer/Manager policy
    public class GamesController : Controller
    {
        private readonly AppDbContext _context;

        public GamesController(AppDbContext context)
        {
            _context = context;
        }

        // Helper to get the logged-in User's ID
        private int GetCurrentUserId()
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            
            // Safely parse the string claim to an integer
            if (int.TryParse(userIdString, out int userId))
            {
                return userId;
            }
            
            return 0; // Fallback if parsing fails (0 will safely match no users in the DB)
        }

        // GET: /Games
        public IActionResult Index(string sentiment, string searchTerm, DateTime? date, int page = 1)
        {
            var userId = GetCurrentUserId();

            // 1. Get ONLY the Game IDs assigned to this developer from the junction table
            // Replace 'DeveloperGames' with your actual junction table name
            var developerGameIds = _context.DeveloperGames
                .Where(dg => dg.UserId == userId)
                .Select(dg => dg.GameId)
                .ToList();

            // 2. Filter the ViewGameList query by those IDs
            var query = _context.ViewGameList
                .Where(g => developerGameIds.Contains(g.GameId))
                .AsQueryable();

            // Search
            if (!string.IsNullOrEmpty(searchTerm))
                query = query.Where(g => g.AppName.Contains(searchTerm) || g.AppId.Contains(searchTerm));

            // Sentiment
            if (!string.IsNullOrEmpty(sentiment))
            {
                if (sentiment == "Positive") query = query.Where(g => g.AvgSentiment >= 0.3m);
                else if (sentiment == "Negative") query = query.Where(g => g.AvgSentiment <= -0.3m);
                else query = query.Where(g => g.AvgSentiment > -0.3m && g.AvgSentiment < 0.3m);
            }

            // Date
            if (date.HasValue)
                query = query.Where(g => g.ReleaseDate.HasValue && g.ReleaseDate.Value.Date == date.Value.Date);

            // Pagination
            var totalItems = query.Count();
            var items = query.OrderBy(g => g.AppName)
                             .Skip((page - 1) * 10)
                             .Take(10)
                             .ToList();

            var model = new PagedResult<ViewGameList>
            {
                Items = items,
                PageNumber = page,
                PageSize = 10,
                TotalItems = totalItems
            };

            // Pass stats for the top badges
            ViewBag.TotalGames = totalItems;
            ViewBag.PositiveGames = query.Count(g => g.AvgSentiment >= 0.3m);
            ViewBag.NegativeGames = query.Count(g => g.AvgSentiment <= -0.3m);

            ViewBag.Genres = _context.ViewGameList.Select(g => g.Genre).Distinct().ToList();
            ViewBag.Sources = _context.ViewGameList.Select(g => g.Source).Distinct().ToList();

            return View(model);
        }

        // GET: Games/Details/5
        public async Task<IActionResult> Details(int id)
        {
            int userId = GetCurrentUserId();
            
            // Security Check: Ensure this developer is assigned to this game
            var isAuthorized = await _context.DeveloperGames.AnyAsync(dg => dg.UserId == userId && dg.GameId == id);
            if (!isAuthorized) return Forbid(); 

            var game = await _context.Games.FindAsync(id);
            if (game == null)
            {
                return NotFound();
            }

            return PartialView("_DetailsGameModal", game);
        }


        // GET: Games/Create
        public IActionResult Create()
        {
            // Pass a new empty game so the modal knows it's a creation (GameId will be 0)
            return PartialView("_GamesModal", new Game());
        }

        // POST: Games/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(Game game)
        {
            if (ModelState.IsValid)
            {
                _context.Games.Add(game);
                _context.SaveChanges();
                return Json(new { success = true });
            }
            // If validation fails, return the same view so the user sees errors
            return PartialView("_GamesModal", game);
        }

        // GET: Games/Edit/5
        public async Task<IActionResult> Edit(int id)
        {
            int userId = GetCurrentUserId();
            var isAuthorized = await _context.DeveloperGames.AnyAsync(dg => dg.UserId == userId && dg.GameId == id);
            
            if (!isAuthorized) return Forbid(); 

            var game = await _context.Games.FindAsync(id);
            if (game == null) return NotFound();

            // Point to the consolidated view
            return PartialView("_GamesModal", game);
        }

        // POST: Games/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Game game)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    _context.Update(game);
                    await _context.SaveChangesAsync();
                    return Json(new { success = true }); // Update this to match your AJAX setup!
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!_context.Games.Any(e => e.GameId == id))
                        return NotFound();
                    throw;
                }
            }

            // If validation fails, return the same view
            return PartialView("_GamesModal", game);
        }


        // GET: Games/Delete/5
        public async Task<IActionResult> Delete(int id)
        {
            int userId = GetCurrentUserId();
            
            // Both dg.UserId and userId are now integers!
            var isAuthorized = await _context.DeveloperGames.AnyAsync(dg => dg.UserId == userId && dg.GameId == id);
            
            if (!isAuthorized) return Forbid();

            var game = await _context.Games.FindAsync(id);
            if (game == null) return NotFound();

            return PartialView("_DeleteGameModal", game); 
        }

        


        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int GameId)
        {
            try
            {


                // Reload from DB to ensure navigation properties are included
                var gameEntity = await _context.Games
                    .Include(g => g.Reviews)
                        .ThenInclude(r => r.Sentiments)
                    .FirstOrDefaultAsync(g => g.GameId == GameId);

                if (gameEntity == null)
                    return NotFound();

                // 2. Copy the game into ArchivedGames
                var archivedGame = new ArchivedGame
                {
                    OriginalGameId = gameEntity.GameId,
                    AppId = gameEntity.AppId,
                    AppName = gameEntity.AppName,
                    Genre = gameEntity.Genre,
                    ReleaseDate = gameEntity.ReleaseDate,
                    Developer = gameEntity.Developer,
                    Publisher = gameEntity.Publisher,
                    Description = gameEntity.Description,
                    Source = gameEntity.Source,
                    ArchivedAt = DateTime.Now
                };
                _context.ArchivedGames.Add(archivedGame);

                // 3. Copy reviews into ArchivedReviews
                foreach (var review in gameEntity.Reviews)
                {
                    var archivedReview = new ArchivedReview
                    {
                        OriginalReviewId = review.ReviewId,
                        ReviewText = review.ReviewText,
                        ReviewVotes = review.ReviewVotes,
                        ReviewDate = review.ReviewDate,
                        ReviewerId = review.ReviewerId,
                        ReviewScoreNumeric = review.ReviewScoreNumeric,
                        ReviewRecommendation = review.ReviewRecommendation,
                        OriginalGameId = review.GameId,
                        ArchivedAt = DateTime.Now
                    };
                    _context.ArchivedReviews.Add(archivedReview);
                }

                // 4. Delete child entities (in correct order)
                foreach (var review in gameEntity.Reviews)
                {
                    _context.ReviewSentiments.RemoveRange(review.Sentiments); // delete sentiments first
                }
                _context.Reviews.RemoveRange(gameEntity.Reviews); // then delete reviews
                _context.Games.Remove(gameEntity); // finally delete the game

                // 5. Commit transaction
                await _context.SaveChangesAsync();
                return Json(new { success = true });

            }
            catch (Exception ex)
            {
                // For debugging: return error details to client
                return Json(new
                {
                    success = false,
                    message = ex.Message,
                    inner = ex.InnerException?.Message,
                    stack = ex.StackTrace
                });
            }

        }

    }
}