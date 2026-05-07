using Microsoft.AspNetCore.Mvc;
using AmazonReviewsCRM.Data;
using Microsoft.EntityFrameworkCore;
using AmazonReviewsCRM.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;
using System.Text;
using Newtonsoft.Json;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageReviews")]
    public class ReviewsController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache; 

        public ReviewsController(AppDbContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        private int GetCurrentUserId()
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(userIdString, out int userId)) return userId;
            return 0;
        }

        // --- HELPER: Get Cached Game IDs ---
        private async Task<List<int>> GetAuthorizedGameIdsAsync(int userId)
        {
            string cacheKey = $"AssignedGames_User_{userId}";
            
            // Try to get IDs from cache
            if (!_cache.TryGetValue(cacheKey, out List<int> authorizedGameIds))
            {
                // Cache miss: Query the database
                authorizedGameIds = await _context.DeveloperGames
                    .Where(dg => dg.UserId == userId)
                    .Select(dg => dg.GameId)
                    .ToListAsync();

                // Cache the results for 30 minutes (resets timer every time accessed)
                var cacheOptions = new MemoryCacheEntryOptions()
                    .SetSlidingExpiration(TimeSpan.FromMinutes(30));

                _cache.Set(cacheKey, authorizedGameIds, cacheOptions);
            }

            return authorizedGameIds;
        }


        // GET: /Reviews/
        public async Task<IActionResult> Index(
            string? searchTerm,
            string? sentiment,
            string? confidenceFilter,
            string? sortOrder, 
            DateTime? date,
            int page = 1,
            int pageSize = 20)
        {
            int userId = GetCurrentUserId();
            bool isDataAnalyst = User.IsInRole("Data Analyst"); 
            var authorizedGameIds = await GetAuthorizedGameIdsAsync(userId);

            // Base Query: Include Game so we can display AppName in the View
            var query = _context.Reviews
                .Include(r => r.Game)
                .Include(r => r.Sentiments)
                .AsNoTracking();

            // 1. Security Filter
            if (!isDataAnalyst)
            {
                // If they have no games assigned, return an empty set early
                if (!authorizedGameIds.Any())
                {
                    ViewBag.TotalReviews = 0; ViewBag.PositiveReviews = 0; ViewBag.NegativeReviews = 0;
                    
                    // NEW: Return the correct view file even on an empty set
                    string emptyViewName = isDataAnalyst ? "AnalystIndex" : "DeveloperIndex";
                    return View(emptyViewName, new PagedResult<Review> { Items = new List<Review>(), PageNumber = 1, TotalItems = 0, PageSize = pageSize });
                }
                // Both developers and non-admin analysts only see games assigned to them
                query = query.Where(r => authorizedGameIds.Contains(r.GameId));
            }

            // 2. Apply Search & Filters
            if (!string.IsNullOrEmpty(searchTerm))
            {
                query = query.Where(r => r.ReviewText.Contains(searchTerm) || r.Game.AppName.Contains(searchTerm));
            }

            if (date.HasValue)
            {
                query = query.Where(r => r.ReviewDate >= date.Value);
            }

            // 3. Stat Calculations for the View Badges (Calculated before Pagination)
            ViewBag.TotalReviews = await query.CountAsync();
            
            ViewBag.PositiveReviews = await query.CountAsync(r => 
                r.Sentiments.Any(s => s.PredictedSentiment == "Positive"));
                
            ViewBag.NegativeReviews = await query.CountAsync(r => 
                r.Sentiments.Any(s => s.PredictedSentiment == "Negative"));

            // Filter by sentiment
            if (!string.IsNullOrEmpty(sentiment))
            {
                if (sentiment == "Positive")
                {
                    query = query.Where(r => r.Sentiments.Any(s => s.PredictedSentiment == "Positive"));
                }
                else if (sentiment == "Negative")
                {
                    query = query.Where(r => r.Sentiments.Any(s => s.PredictedSentiment == "Negative"));
                }
                else if (sentiment == "Neutral")
                {
                    query = query.Where(r => r.Sentiments.Any(s => s.PredictedSentiment == "Neutral"));
                }
                else if (sentiment == "Unprocessed")
                {
                    query = query.Where(r => !r.Sentiments.Any());
                }
            }

            // Filter by Confidence Score 
            if (!string.IsNullOrEmpty(confidenceFilter))
            {
                if (confidenceFilter == "under50")
                    query = query.Where(r => r.Sentiments.Any(s => s.ConfidenceScore < 0.50m));
                else if (confidenceFilter == "over50")
                    query = query.Where(r => r.Sentiments.Any(s => s.ConfidenceScore >= 0.50m));
                else if (confidenceFilter == "over80")
                    query = query.Where(r => r.Sentiments.Any(s => s.ConfidenceScore >= 0.80m));
                else if (confidenceFilter == "over95")
                    query = query.Where(r => r.Sentiments.Any(s => s.ConfidenceScore >= 0.95m));
            }

            // NEW: 4. Apply Sorting (Essential for Analyst Workflows 1 and 4)
            ViewBag.CurrentSort = sortOrder; // Pass back to the view to keep dropdowns selected
            switch (sortOrder)
            {
                case "votes_desc":
                    // Workflow 4: Outlier & Community Impact (Most helpful reviews first)
                    query = query.OrderByDescending(r => r.ReviewVotes);
                    break;
                case "confidence_asc":
                    // Workflow 1: ML Calibration (Lowest confidence edge cases first)
                    query = query.OrderBy(r => r.Sentiments.Min(s => s.ConfidenceScore));
                    break;
                case "date_desc":
                default:
                    // Default behavior
                    query = query.OrderByDescending(r => r.ReviewDate);
                    break;
            }

            // 5. Pagination
            var totalCount = await query.CountAsync();
            var reviews = await query
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pagedResult = new PagedResult<Review>
            {
                Items = reviews,
                TotalItems = totalCount,
                PageNumber = page,
                PageSize = pageSize
            };

            // NEW: 6. Return distinct views based on role
            if (isDataAnalyst)
            {
                // Requires an AnalystIndex.cshtml file in your Views/Reviews folder
                return View("AnalystIndex", pagedResult); 
            }
            else
            {
                // Requires a DeveloperIndex.cshtml file in your Views/Reviews folder
                return View("DeveloperIndex", pagedResult); 
            }
        }


        // GET: Reviews/Edit/5
        public async Task<IActionResult> Edit(int id)
        {
            int userId = GetCurrentUserId();
            bool isAnalyst = User.IsInRole("Data Analyst");
            var authorizedGameIds = await GetAuthorizedGameIdsAsync(userId);

            // UPDATED: Using Include() to fetch the associated sentiments
            var review = await _context.Reviews
                .Include(r => r.Sentiments) 
                .FirstOrDefaultAsync(r => r.ReviewId == id);

            if (review == null) return NotFound();

            if (!isAnalyst && !authorizedGameIds.Contains(review.GameId)) return Forbid();

            var gamesQuery = _context.Games.AsQueryable();
            if (!isAnalyst) gamesQuery = gamesQuery.Where(g => authorizedGameIds.Contains(g.GameId));

            ViewBag.Games = await gamesQuery.Select(g => new { g.GameId, g.AppName }).ToListAsync();

            return PartialView("_EditReviewModal", review);
        }


        // POST: Reviews/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Review review, int SentimentId, string PredictedSentiment, decimal? ConfidenceScore)
        {
            int userId = GetCurrentUserId();
            var authorizedGameIds = await GetAuthorizedGameIdsAsync(userId);

            // Fetch the REAL review from the database to securely check authorization
            // (Never trust the GameId passed from the frontend form!)
            var existingReview = await _context.Reviews.AsNoTracking().FirstOrDefaultAsync(r => r.ReviewId == id);
            
            if (existingReview == null) return NotFound();
            if (!authorizedGameIds.Contains(existingReview.GameId)) return Forbid();

            try
            {
                // 1. Handle the manual sentiment override ONLY
                if (!string.IsNullOrEmpty(PredictedSentiment))
                {
                    if (SentimentId > 0)
                    {
                        // Update existing sentiment
                        var existingSentiment = await _context.Set<ReviewSentiment>().FindAsync(SentimentId);
                        if (existingSentiment != null)
                        {
                            existingSentiment.PredictedSentiment = PredictedSentiment;
                            existingSentiment.ConfidenceScore = ConfidenceScore;
                            _context.Update(existingSentiment);
                        }
                    }
                    else
                    {
                        // If no sentiment existed yet, create a new one
                        _context.Add(new ReviewSentiment
                        {
                            ReviewId = id,
                            PredictedSentiment = PredictedSentiment,
                            ConfidenceScore = ConfidenceScore ?? 1.0m
                        });
                    }

                    // 2. Save ONLY the sentiment changes
                    await _context.SaveChangesAsync();
                }

                // 3. Return JSON success so the AJAX script can close the modal and reload
                return Json(new { success = true }); 
            }
            catch (Exception ex)
            {
                // If something goes wrong, log the error and return the form so the user sees it failed
                // Console.WriteLine(ex.Message); // Optional: log for debugging
                
                ViewBag.Games = await _context.Games.Select(g => new { g.GameId, g.AppName }).ToListAsync();
                
                // Re-fetch sentiments so the modal doesn't crash when reloading
                var reviewToReturn = await _context.Reviews.Include(r => r.Sentiments).FirstOrDefaultAsync(r => r.ReviewId == id);
                return PartialView("_EditReviewModal", reviewToReturn);
            }
        }

        [HttpPost]
        public async Task<IActionResult> AnalyzeSentiment([FromBody] List<int> reviewIds)
        {
            if (reviewIds == null || reviewIds.Count == 0)
                return BadRequest("No reviews selected.");

            try
            {
                int userId = GetCurrentUserId();
                bool isAdmin = User.IsInRole("Admin");
                var authorizedGameIds = await GetAuthorizedGameIdsAsync(userId);

                // Fetch reviews, ensuring the user is authorized to analyze them
                var reviews = await _context.Reviews
                    .Where(r => reviewIds.Contains(r.ReviewId))
                    .Where(r => isAdmin || authorizedGameIds.Contains(r.GameId)) // Security Check!
                    .Select(r => new { r.ReviewId, r.ReviewText })
                    .ToListAsync();

                if (!reviews.Any())
                    return BadRequest("No authorized reviews found to process.");

                using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5000/predict") };

                var requestData = reviews.Select(r => new { review_id = r.ReviewId, text = r.ReviewText }).ToList();
                var json = JsonConvert.SerializeObject(requestData);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await client.PostAsync("", content); // Removed "predict" from here since it's in BaseAddress
                response.EnsureSuccessStatusCode();

                var responseJson = await response.Content.ReadAsStringAsync();
                var predictions = JsonConvert.DeserializeObject<List<SentimentPrediction>>(responseJson);

                if (predictions == null || predictions.Any(p => p.PredictedSentiment == null))
                    return BadRequest("Invalid prediction response.");

                foreach (var pred in predictions)
                {
                    await InsertOrReplaceSentimentAsync(pred.ReviewId, pred.PredictedSentiment, pred.Confidence);
                }

                // return Json(new { processedCount = predictions.Count });
                return Json(predictions);
            }
            catch (Exception ex)
            {
                return BadRequest($"Error running sentiment analysis: {ex.Message}");
            }
        }

        private async Task InsertOrReplaceSentimentAsync(int reviewId, string sentiment, decimal confidence)
        {
            var existing = await _context.ReviewSentiments
                .FirstOrDefaultAsync(s => s.ReviewId == reviewId);

            if (existing == null)
            {
                _context.ReviewSentiments.Add(new ReviewSentiment
                {
                    ReviewId = reviewId,
                    PredictedSentiment = sentiment,
                    ConfidenceScore = confidence
                });
            }
            else
            {
                existing.PredictedSentiment = sentiment;
                existing.ConfidenceScore = confidence;
                _context.ReviewSentiments.Update(existing);
            }

            await _context.SaveChangesAsync();
        }
    }
}