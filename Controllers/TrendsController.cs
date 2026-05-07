using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System;
using System.Linq;
using System.Threading.Tasks;
using AmazonReviewsCRM.Data; 
using AmazonReviewsCRM.Models;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageTrends")]
    public class TrendsController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache; 

        public TrendsController(AppDbContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        // 1. Returns the actual HTML page where the charts will live
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            // Use caching so the page loads instantly after the very first visit
            if (!_cache.TryGetValue("Global_Badge_Stats", out (string Total, string Positive, string Confidence) cachedStats))
            {
                var rawStats = await _context.Reviews
                    .Where(r => r.Sentiments.Any())
                    .Select(r => new
                    {
                        Sentiment = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().PredictedSentiment,
                        Confidence = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().ConfidenceScore
                    })
                    .ToListAsync();

                int totalReviews = rawStats.Count;
                int positiveCount = rawStats.Count(x => x.Sentiment == "positive");
                
                // Calculate percentages safely (avoiding divide-by-zero)
                double avgPos = totalReviews > 0 ? ((double)positiveCount / totalReviews) * 100 : 0;
                
                var confidenceScores = rawStats.Where(x => x.Confidence.HasValue).Select(x => x.Confidence.Value).ToList();
                decimal avgConf = confidenceScores.Any() ? confidenceScores.Average() * 100m : 0m;

                // Format the numbers beautifully (e.g., "31,000" and "85.2%")
                cachedStats = (
                    Total: totalReviews.ToString("N0"),
                    Positive: Math.Round(avgPos, 1).ToString() + "%",
                    Confidence: Math.Round(avgConf, 1).ToString() + "%"
                );

                _cache.Set("Global_Badge_Stats", cachedStats, TimeSpan.FromHours(12));
            }

            // Assign the cached values to the ViewBag
            ViewBag.TotalAnalyzed = cachedStats.Total;
            ViewBag.AvgPositive = cachedStats.Positive;
            ViewBag.AvgConfidence = cachedStats.Confidence;

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> SearchGamesAutocomplete(string q)
        {
            if (string.IsNullOrWhiteSpace(q) || q.Length < 3)
                return Json(new List<string>());

            // Query the Games table directly. 
            // NOTE: Change 'AppName' to 'Title' if your Game entity uses Title instead!
            var games = await _context.Games
                .Where(g => g.AppName.Contains(q))
                .Select(g => g.AppName)
                .Distinct()
                .Take(5) // Limit to top 5 matches
                .ToListAsync();

            return Json(games);
        }

        // --- JSON API Endpoints for Chart.js ---

        // 1. Portfolio Breakdown (Stacked Bar Chart)
        [HttpGet]
        public async Task<IActionResult> GetPortfolioBreakdown(string? searchGame = null, DateTime? startDate = null, DateTime? endDate = null)
        {
            var query = _context.Reviews.Where(r => r.Game != null && r.Sentiments.Any());

            // --- Apply Dynamic Filters ---
            if (!string.IsNullOrEmpty(searchGame))
            {
                var selectedGames = searchGame.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim()).ToList();
                query = query.Where(r => selectedGames.Contains(r.Game.AppName));
            }
            if (startDate.HasValue) query = query.Where(r => r.ReviewDate >= startDate.Value);
            if (endDate.HasValue) query = query.Where(r => r.ReviewDate < endDate.Value.AddDays(1));

            var data = await query
                .Select(r => new
                {
                    GameTitle = r.Game.AppName,
                    LatestSentiment = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().PredictedSentiment
                })
                .GroupBy(x => x.GameTitle)
                .Select(g => new
                {
                    Game = g.Key,
                    Positive = g.Count(x => x.LatestSentiment == "Positive"),
                    Neutral = g.Count(x => x.LatestSentiment == "Neutral"),
                    Negative = g.Count(x => x.LatestSentiment == "Negative")
                })
                .ToListAsync();

            return Json(data);
        }

        // 2. Timeline Post-Mortem (Line Chart)
        [HttpGet]
        public async Task<IActionResult> GetTimelineData(string? searchGame = null, DateTime? startDate = null, DateTime? endDate = null)
        {
            // 1. Build the cache key using the new searchGame variable
            string cacheKey = $"Timeline_{searchGame ?? "All"}_{startDate?.ToString("yyyyMMdd") ?? "Any"}_{endDate?.ToString("yyyyMMdd") ?? "Any"}";

            if (!_cache.TryGetValue(cacheKey, out object cachedData))
            {
                var query = _context.Reviews
                    .Where(r => r.ReviewDate != null && r.Sentiments.Any());

                // 2. NEW LOGIC: Handle the comma-separated multi-select games!
                if (!string.IsNullOrEmpty(searchGame))
                {
                    // Split "Cyber Odyssey, Medieval Quest" into a clean List of strings
                    var selectedGames = searchGame.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                                  .Select(g => g.Trim())
                                                  .ToList();

                    // Tell Entity Framework: "Only get reviews where the Game AppName is IN this list"
                    query = query.Where(r => selectedGames.Contains(r.Game.AppName));
                }

                // 3. Keep your existing Date filters
                if (startDate.HasValue)
                {
                    query = query.Where(r => r.ReviewDate >= startDate.Value);
                }
                if (endDate.HasValue)
                {
                    query = query.Where(r => r.ReviewDate < endDate.Value.AddDays(1)); 
                }

                // 4. Execute the rest of your logic exactly as before
                var rawData = await query
                    .Select(r => new
                    {
                        ReviewDate = r.ReviewDate.Value.Date,
                        LatestSentiment = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().PredictedSentiment
                    })
                    .GroupBy(x => x.ReviewDate)
                    .Select(g => new
                    {
                        RawDate = g.Key,
                        Positive = g.Count(x => x.LatestSentiment == "Positive"),
                        Negative = g.Count(x => x.LatestSentiment == "Negative")
                    })
                    .OrderBy(x => x.RawDate)
                    .ToListAsync();

                var formattedData = rawData.Select(x => new
                {
                    Date = x.RawDate.ToString("yyyy-MM-dd"),
                    Positive = x.Positive,
                    Negative = x.Negative
                });

                cachedData = formattedData;
                _cache.Set(cacheKey, cachedData, TimeSpan.FromHours(12));
            }

            return Json(cachedData);
        }

        // 3. AI Confidence Distribution (Histogram/Bar Chart)
        [HttpGet]
        public async Task<IActionResult> GetConfidenceDistribution(string? searchGame = null, DateTime? startDate = null, DateTime? endDate = null)
        {
            // Build a dynamic cache key that respects all filters
            string cacheKey = $"Confidence_{searchGame ?? "All"}_{startDate?.ToString("yyyyMMdd") ?? "Any"}_{endDate?.ToString("yyyyMMdd") ?? "Any"}";

            if (!_cache.TryGetValue(cacheKey, out object cachedData))
            {
                var query = _context.Reviews.Where(r => r.Sentiments.Any());

                // --- Apply Dynamic Filters ---
                if (!string.IsNullOrEmpty(searchGame))
                {
                    var selectedGames = searchGame.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim()).ToList();
                    query = query.Where(r => r.Game != null && selectedGames.Contains(r.Game.AppName));
                }
                if (startDate.HasValue) query = query.Where(r => r.ReviewDate >= startDate.Value);
                if (endDate.HasValue) query = query.Where(r => r.ReviewDate < endDate.Value.AddDays(1));

                var scores = await query
                    .Select(r => r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().ConfidenceScore)
                    .Where(score => score != null)
                    .ToListAsync();

                var percentageScores = scores.Select(score => score.Value * 100m).ToList();

                var distribution = new[] { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90 }
                    .Select(bracket => new
                    {
                        Bracket = $"{bracket}-{bracket + 9}%",
                        Count = percentageScores.Count(score => score >= bracket && score < bracket + 10)
                    })
                    .ToList();

                distribution.Add(new
                {
                    Bracket = "100%",
                    Count = percentageScores.Count(score => score >= 100)
                });

                cachedData = distribution;
                _cache.Set(cacheKey, cachedData, TimeSpan.FromHours(12));
            }

            return Json(cachedData);
        }

        // 4. Sentiment vs. Review Length Correlation (Bar Chart)
        [HttpGet]
        public async Task<IActionResult> GetReviewLengthData(string? searchGame = null, DateTime? startDate = null, DateTime? endDate = null)
        {
            var query = _context.Reviews.Where(r => r.ReviewText != null && r.Sentiments.Any());

            // --- Apply Dynamic Filters ---
            if (!string.IsNullOrEmpty(searchGame))
            {
                var selectedGames = searchGame.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim()).ToList();
                query = query.Where(r => r.Game != null && selectedGames.Contains(r.Game.AppName));
            }
            if (startDate.HasValue) query = query.Where(r => r.ReviewDate >= startDate.Value);
            if (endDate.HasValue) query = query.Where(r => r.ReviewDate < endDate.Value.AddDays(1));

            var data = await query
                .Select(r => new
                {
                    Length = r.ReviewText.Length,
                    LatestSentiment = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().PredictedSentiment
                })
                .GroupBy(x => x.LatestSentiment)
                .Select(g => new
                {
                    Sentiment = g.Key,
                    AverageLength = Math.Round(g.Average(x => x.Length), 0)
                })
                .ToListAsync();

            return Json(data);
        }

        // 5. The Influence Scatter Plot (Upvotes vs. Sentiment)
        [HttpGet]
        public async Task<IActionResult> GetStressTestScatterData(string? searchGame = null, DateTime? startDate = null, DateTime? endDate = null)
        {
            var query = _context.Reviews.Where(r => !string.IsNullOrEmpty(r.ReviewText) && r.Sentiments.Any());

            // --- Apply Dynamic Filters ---
            if (!string.IsNullOrEmpty(searchGame))
            {
                var selectedGames = searchGame.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim()).ToList();
                query = query.Where(r => r.Game != null && selectedGames.Contains(r.Game.AppName));
            }
            if (startDate.HasValue) query = query.Where(r => r.ReviewDate >= startDate.Value);
            if (endDate.HasValue) query = query.Where(r => r.ReviewDate < endDate.Value.AddDays(1));

            var rawData = await query
                .Select(r => new
                {
                    TextLength = r.ReviewText.Length,
                    Confidence = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().ConfidenceScore,
                    Sentiment = r.Sentiments.OrderByDescending(s => s.SentimentId).FirstOrDefault().PredictedSentiment,
                    GameTitle = r.Game.AppName,
                    FullText = r.ReviewText
                })
                .Where(x => x.Confidence != null)
                .ToListAsync();

            var data = rawData.Select(x => new
            {
                x = x.TextLength,
                y = x.Confidence.Value * 100m,
                game = x.GameTitle,
                sentiment = x.Sentiment,
                snippet = x.FullText.Length > 60 ? x.FullText.Substring(0, 57) + "..." : x.FullText
            });

            return Json(data);
        }
    }
}