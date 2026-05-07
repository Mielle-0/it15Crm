using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Collections.Generic;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization; 
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Mvc;
using AmazonReviewsCRM.Data;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IMemoryCache _cache; 

        public DashboardController(
                AppDbContext context,
                IConfiguration configuration, 
                IHttpClientFactory httpClientFactory,
                IMemoryCache cache)
        {
            _context = context;
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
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


        public async Task<IActionResult> Index(int page = 1)
        {
            var role = User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value ?? "Guest";
            
            switch (role)
            {
                case "System Administrator":
                    return await GetAdminDashboard(page);
                    
                case "Data Analyst":
                    return await GetDataAnalystDashboard();

                case "Game Developer":
                    return await GetDeveloperDashboard();

                default:
                    return View("Index"); // Fallback for Stakeholders/Guests
            }
        }

        [HttpGet("test")]
        public IActionResult Test()
        {
            return Ok("Dashboard controller is working!");
        }

        private async Task<IActionResult> GetDeveloperDashboard()
        {
            // --------------------------------------------------------
            // 0. Security & Scoping
            // --------------------------------------------------------
            // Retrieve the currently logged-in user's ID (keep your existing logic for this)
            int userId = GetCurrentUserId(); 

            // Query the junction table to get the Game IDs assigned to this specific developer
            // (Assumes you have public DbSet<DeveloperGame> DeveloperGames { get; set; } in your DbContext)
            var authorizedGameIds = await _context.DeveloperGames
                .Where(dg => dg.UserId == userId)
                .Select(dg => dg.GameId)
                .ToListAsync();

            if (authorizedGameIds == null || !authorizedGameIds.Any())
            {
                // If they have no games assigned, return an empty dashboard to prevent errors
                ViewBag.TotalReviews = 0;
                ViewBag.OverallPositivity = 0;
                ViewBag.CriticalIssuesCount = 0;
                ViewBag.UnprocessedReviewsCount = 0; // Added
                ViewBag.LowConfidenceReviews = new List<dynamic>(); // Added
                ViewBag.GamePerformance = new List<dynamic>(); // Added

                // Add a message so you know WHY it's empty
                ViewBag.ErrorMessage = $"No games found for User ID: {userId}";
                
                return View("Developer");
            }

            // Create a base query restricted to ONLY the developer's games using an SQL IN clause
            var myReviewsQuery = _context.Reviews
                .Where(r => authorizedGameIds.Contains(r.GameId))
                .Join(_context.ReviewSentiments, r => r.ReviewId, rs => rs.ReviewId, (r, rs) => new { r, rs });

            // --------------------------------------------------------
            // 1. KPI Cards
            // --------------------------------------------------------
            int totalReviews = await myReviewsQuery.CountAsync();
            ViewBag.TotalReviews = totalReviews;

            int posCount = await myReviewsQuery.CountAsync(x => x.rs.PredictedSentiment == "Positive");
            int neuCount = await myReviewsQuery.CountAsync(x => x.rs.PredictedSentiment == "Neutral");
            int negCount = await myReviewsQuery.CountAsync(x => x.rs.PredictedSentiment == "Negative");

            ViewBag.OverallPositivity = totalReviews > 0 
                ? Math.Round(((double)posCount / totalReviews) * 100, 1) 
                : 0;

            // Pass chart data for the Donut Chart
            ViewBag.PosCount = posCount;
            ViewBag.NeuCount = neuCount;
            ViewBag.NegCount = negCount;

            // --------------------------------------------------------
            // Unprocessed Reviews (Awaiting AI)
            // --------------------------------------------------------
            // We query the main Reviews table directly and look for records 
            // where no matching ReviewSentiment exists.
            ViewBag.UnprocessedReviewsCount = await _context.Reviews
                .Where(r => authorizedGameIds.Contains(r.GameId) && !r.Sentiments.Any())
                .CountAsync();

            // --------------------------------------------------------
            // 2. Chart Data: Historical Review Timeline
            // --------------------------------------------------------
            var volumeData = await myReviewsQuery
                .Where(x => x.r.ReviewDate.HasValue)
                .GroupBy(x => x.r.ReviewDate.Value.Date)
                .Select(g => new { Date = g.Key, Count = g.Count() })
                .OrderBy(x => x.Date)
                .ToListAsync();

            ViewBag.TimelineLabels = volumeData.Select(v => v.Date.ToString("MMM dd, yyyy")).ToArray();
            ViewBag.TimelineData = volumeData.Select(v => v.Count).ToArray();

            // --------------------------------------------------------
            // 3. Table 1: Low Confidence AI Predictions
            // --------------------------------------------------------
            ViewBag.LowConfidenceReviews = await myReviewsQuery
                // Define what "Low Confidence" means here (e.g., under 60% confidence)
                .Where(x => x.rs.ConfidenceScore < 0.6m) 
                .Join(_context.Games, x => x.r.GameId, g => g.GameId, (x, g) => new 
                {
                    ReviewId = x.r.ReviewId,
                    ReviewText = x.r.ReviewText,
                    ReviewDate = x.r.ReviewDate ?? DateTime.MinValue,
                    PredictedSentiment = x.rs.PredictedSentiment,
                    ConfidenceScore = x.rs.ConfidenceScore ?? 0m,
                    GameName = g.AppName
                })
                .OrderBy(x => x.ConfidenceScore) // Bring the most confusing reviews to the top
                .Take(10)
                .ToListAsync();

            // --------------------------------------------------------
            // 4. Table 2: Portfolio Performance (Fixed to show ALL games)
            // --------------------------------------------------------
            // 1. Fetch ALL games assigned to the developer, regardless of review count
            var allAssignedGames = await _context.Games
                .Where(g => authorizedGameIds.Contains(g.GameId))
                .Select(g => new { g.GameId, g.AppName })
                .ToListAsync();

            // 2. Calculate the review stats grouped by GameId
            var gameStats = await myReviewsQuery
                .GroupBy(x => x.r.GameId)
                .Select(g => new 
                {
                    GameId = g.Key,
                    TotalReviews = g.Count(),
                    Positives = g.Count(x => x.rs.PredictedSentiment == "Positive")
                })
                .ToDictionaryAsync(k => k.GameId, v => v);

            // 3. Merge them in C# memory. 
            // This guarantees games with 0 reviews still appear in the list!
            ViewBag.GamePerformance = allAssignedGames.Select(g => 
            {
                // Check if the game has stats, otherwise default to 0
                bool hasReviews = gameStats.TryGetValue(g.GameId, out var stats);
                int total = hasReviews ? stats.TotalReviews : 0;
                int pos = hasReviews ? stats.Positives : 0;

                return new 
                {
                    GameName = g.AppName,
                    TotalReviews = total,
                    PositivityRatio = total > 0 
                        ? Math.Round(((double)pos / total) * 100, 1) 
                        : 0
                };
            })
            .OrderByDescending(x => x.TotalReviews) // Sort so games with data are at the top
            .ThenByDescending(x => x.PositivityRatio)
            .ToList();

            return View("Developer");
        }

        private async Task<IActionResult> GetAdminDashboard(int page = 1)
        {
            // 1. System User & Review Metrics
            ViewBag.TotalUsers = await _context.Users.CountAsync();
            ViewBag.ActiveUsers = await _context.Users.CountAsync(u => u.Active);
            ViewBag.TotalReviewsProcessed = await _context.Reviews.CountAsync();

            // 2. Build the Base Query (Does NOT execute against the database yet)
            var alertsQuery = _context.ReviewSentiments
                .Where(rs => rs.ConfidenceScore < 0.5m)
                .Join(_context.Reviews, rs => rs.ReviewId, r => r.ReviewId, (rs, r) => new { rs, r })
                .Join(_context.Games, x => x.r.GameId, g => g.GameId, (x, g) => new 
                {
                    ReviewId = x.r.ReviewId,
                    Game = g.AppName,
                    PredictedSentiment = x.rs.PredictedSentiment,
                    ConfidenceScore = x.rs.ConfidenceScore ?? 0m,
                    ReviewText = x.r.ReviewText,
                    ReviewDate = x.r.ReviewDate
                });

            // 3. Pagination Math
            int pageSize = 10;
            int totalItems = await alertsQuery.CountAsync(); // Executes a fast COUNT() in SQL
            int totalPages = (int)Math.Ceiling((double)totalItems / pageSize);

            ViewBag.LowConfidenceCount = totalItems;
            ViewBag.CurrentPage = page;
            ViewBag.TotalPages = totalPages;
            ViewBag.TotalItems = totalItems;

            // 4. Fetch Paginated Data & Map it ONCE
            ViewBag.Alerts = await alertsQuery
                .OrderByDescending(a => a.ReviewDate)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(a => new LowConfidenceAlert 
                {
                    ReviewId = a.ReviewId,
                    Game = a.Game,
                    PredictedSentiment = a.PredictedSentiment,
                    ConfidenceScore = a.ConfidenceScore,
                    // Truncate cleanly here
                    ReviewText = a.ReviewText,
                    ReviewDate = a.ReviewDate
                })
                .ToListAsync(); 


            bool isApiOnline = false;
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(2); // Don't hang the dashboard if it's offline
                
                string apiUrl = _configuration["MlApi"];
                
                var response = await client.GetAsync(apiUrl);
                
                // If it returns a 200-299 status code, it's online!
                isApiOnline = response.IsSuccessStatusCode;
            }
            catch
            {
                isApiOnline = false; 
            }

            ViewBag.IsMlApiOnline = isApiOnline;

            return View("Admin");
        }

        private async Task<IActionResult> GetDataAnalystDashboard()
        {
            // --------------------------------------------------------
            // 1. KPI Cards (Dataset Snapshot Metrics)
            // --------------------------------------------------------
            int totalReviews = await _context.Reviews.CountAsync();
            ViewBag.TotalReviews = totalReviews;
            
            // Count unique games that actually have reviews in this dataset
            ViewBag.TotalGames = await _context.Reviews.Select(r => r.GameId).Distinct().CountAsync();

            // Base Sentiment Counts (used for KPIs and the Doughnut Chart)
            int posCount = await _context.ReviewSentiments.CountAsync(r => r.PredictedSentiment == "Positive");
            int neuCount = await _context.ReviewSentiments.CountAsync(r => r.PredictedSentiment == "Neutral");
            int negCount = await _context.ReviewSentiments.CountAsync(r => r.PredictedSentiment == "Negative");

            ViewBag.PosCount = posCount;
            ViewBag.NeuCount = neuCount;
            ViewBag.NegCount = negCount;

            // Calculate overall positivity percentage safely
            ViewBag.OverallPositivity = totalReviews > 0 
                ? Math.Round(((double)posCount / totalReviews) * 100, 1) 
                : 0;

            // Mocked export tracking metrics (Replace when you have an Exports table)
            ViewBag.ReportsGenerated = 12;

            // --------------------------------------------------------
            // 2. Chart Data: Original Posting Dates (Volume Timeline)
            // --------------------------------------------------------
            // Groups the scraped reviews by their original post date. 
            // If your dataset spans years, you might want to add .Take(30) or group by Month/Year instead.
            var volumeData = await _context.Reviews
                .Where(r => r.ReviewDate.HasValue)
                .GroupBy(r => r.ReviewDate.Value.Date)
                .Select(g => new { Date = g.Key, Count = g.Count() })
                .OrderBy(x => x.Date)
                .ToListAsync();

            ViewBag.ChartLabels = volumeData.Select(v => v.Date.ToString("MMM dd, yyyy")).ToArray();
            ViewBag.ChartData = volumeData.Select(v => v.Count).ToArray();

            // --------------------------------------------------------
            // 3. Table Data: Dataset Breakdown by Game
            // --------------------------------------------------------
            // This performs an efficient SQL JOIN and GROUP BY to calculate 
            // the sentiment breakdown for each game in the database.
            var breakdownQuery = await _context.Reviews
                .Join(_context.ReviewSentiments, r => r.ReviewId, rs => rs.ReviewId, (r, rs) => new { r, rs })
                .Join(_context.Games, x => x.r.GameId, g => g.GameId, (x, g) => new 
                { 
                    GameName = g.AppName, 
                    Sentiment = x.rs.PredictedSentiment 
                })
                .GroupBy(x => x.GameName)
                .Select(g => new 
                {
                    GameName = g.Key,
                    Total = g.Count(),
                    Positives = g.Count(x => x.Sentiment == "Positive"),
                    Negatives = g.Count(x => x.Sentiment == "Negative"),
                    Neutrals = g.Count(x => x.Sentiment == "Neutral")
                })
                .OrderByDescending(x => x.Total)
                .Take(20) // Limit to top 20 games so the dashboard table doesn't get overloaded
                .ToListAsync();

            // Process the SQL results in C# memory to assign dominant tags and percentages
            ViewBag.GameBreakdown = breakdownQuery.Select(g => 
            {
                string dominant = "Mixed";
                if (g.Positives > g.Negatives && g.Positives > g.Neutrals) dominant = "Positive";
                else if (g.Negatives > g.Positives && g.Negatives > g.Neutrals) dominant = "Negative";

                return new
                {
                    GameName = g.GameName,
                    ReviewCount = g.Total,
                    DominantSentiment = dominant,
                    PositivityRatio = g.Total > 0 ? Math.Round(((double)g.Positives / g.Total) * 100, 1) : 0
                };
            }).ToList();

            // --------------------------------------------------------
            // 4. Table Data: Data Export Status
            // --------------------------------------------------------
            // Mocked data - replace with a query to your export tracking table later
            ViewBag.Exports = new List<dynamic>
            {
                new { FileName = "Dataset_Snapshot_Full.csv", RequestDate = DateTime.Now.AddHours(-2), Status = "Completed" },
                new { FileName = "Negative_Reviews_Only.xlsx", RequestDate = DateTime.Now, Status = "Processing" }
            };

            return View("DataAnalyst");
        }

        [HttpPost]
        public async Task<IActionResult> OverrideSentiment(int ReviewId, string NewSentiment)
        {
            try
            {
                // 1. Find the specific sentiment record using the ReviewId
                var sentimentRecord = await _context.ReviewSentiments
                    .FirstOrDefaultAsync(rs => rs.ReviewId == ReviewId);

                if (sentimentRecord != null)
                {
                    // 2. Update the sentiment
                    sentimentRecord.PredictedSentiment = NewSentiment;
                    
                    // 3. Save to the database
                    await _context.SaveChangesAsync();
                    
                    // Return a 200 OK so the AJAX script knows it worked
                    return Ok(); 
                }

                // Return a 404 if it couldn't find the record
                return NotFound("Record not found.");
            }
            catch (Exception ex)
            {
                // Return a 500 error if the database throws a fit
                return StatusCode(500, ex.Message);
            }
        }
        
        private DashboardExportData GetDashboardData()
        {
            // Collect all dashboard data
            var totalReviews = _context.Reviews.Count();
            
            var sentimentStats = _context.ReviewSentiments
                .GroupBy(s => s.PredictedSentiment.ToLower())
                .Select(g => new SentimentStatItem { Sentiment = g.Key, Count = g.Count() })
                .ToList();
                
            var lowConfidenceAlerts = _context.ReviewSentiments
                .Where(rs => rs.ConfidenceScore < 0.5m)
                .OrderBy(rs => rs.ConfidenceScore)
                .Take(10)
                .Join(_context.Reviews, rs => rs.ReviewId, r => r.ReviewId, (rs, r) => new { rs, r })
                .Join(_context.Games, x => x.r.GameId, g => g.GameId, (x, g) => new LowConfidenceAlert
                {
                    Game = g.AppName,
                    PredictedSentiment = x.rs.PredictedSentiment,
                    ConfidenceScore = x.rs.ConfidenceScore ?? 0m,
                    ReviewText = x.r.ReviewText,
                    ReviewDate = x.r.ReviewDate
                })
                .ToList();
                
            var helpfulReviews = _context.Reviews
                .Join(_context.Games, r => r.GameId, g => g.GameId, (r, g) => new HelpfulReviewItem
                {
                    Game = g.AppName,
                    Title = r.ReviewText,
                    Votes = r.ReviewVotes ?? 0
                })
                .OrderByDescending(x => x.Votes)
                .Take(5)
                .ToList();
                
            return new DashboardExportData
            {
                TotalReviews = totalReviews,
                SentimentStats = sentimentStats,
                LowConfidenceAlerts = lowConfidenceAlerts,
                HelpfulReviews = helpfulReviews,
                ExportDate = DateTime.Now
            };
        }

        [HttpGet("export")]
        public IActionResult Export(string format = "csv")
        {
            try
            {
                Console.WriteLine($"[DEBUG] Export requested for format: {format}");
                
                // Get the same data as the dashboard
                var exportData = GetDashboardData();
                
                Console.WriteLine($"[DEBUG] Export data collected: {exportData.TotalReviews} reviews");
                
                switch (format.ToLower())
                {
                    case "csv":
                        Console.WriteLine("[DEBUG] Exporting as CSV");
                        return ExportToCsv(exportData);
                    case "excel":
                        Console.WriteLine("[DEBUG] Exporting as Excel");
                        return ExportToExcel(exportData);
                    case "json":
                        Console.WriteLine("[DEBUG] Exporting as JSON");
                        return ExportToJson(exportData);
                    case "pdf":
                        Console.WriteLine("[DEBUG] Exporting as PDF");
                        return ExportToPdf(exportData);
                    default:
                        Console.WriteLine($"[DEBUG] Unsupported format: {format}");
                        return BadRequest("Unsupported format");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] Export failed: {ex.Message}");
                Console.WriteLine($"[ERROR] Stack trace: {ex.StackTrace}");
                return StatusCode(500, "Export failed: " + ex.Message);
            }
        }
        
        private IActionResult ExportToCsv(DashboardExportData data)
        {
            var csv = new StringBuilder();
            csv.AppendLine("Amazon Reviews CRM - Analytics Export");
            csv.AppendLine($"Export Date: {data.ExportDate:yyyy-MM-dd HH:mm:ss}");
            csv.AppendLine($"Total Reviews: {data.TotalReviews}");
            csv.AppendLine();
            
            // Sentiment Statistics
            csv.AppendLine("Sentiment Statistics");
            csv.AppendLine("Sentiment,Count");
            foreach (var stat in data.SentimentStats)
            {
                csv.AppendLine($"{stat.Sentiment},{stat.Count}");
            }
            csv.AppendLine();
            
            // Low Confidence Alerts
            csv.AppendLine("Low Confidence Alerts");
            csv.AppendLine("Game,Predicted Sentiment,Confidence Score,Review Date");
            foreach (var alert in data.LowConfidenceAlerts)
            {
                csv.AppendLine($"{alert.Game},{alert.PredictedSentiment},{alert.ConfidenceScore},{alert.ReviewDate:yyyy-MM-dd}");
            }
            
            var bytes = Encoding.UTF8.GetBytes(csv.ToString());
            return File(bytes, "text/csv", $"analytics_export_{DateTime.Now:yyyyMMdd}.csv");
        }
        
        private IActionResult ExportToJson(DashboardExportData data)
        {
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
            
            var json = JsonSerializer.Serialize(data, jsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            return File(bytes, "application/json", $"analytics_export_{DateTime.Now:yyyyMMdd}.json");
        }
        
        private IActionResult ExportToExcel(DashboardExportData data)
        {
            // For now, return CSV with .xlsx extension (you can implement proper Excel export with EPPlus)
            var csv = new StringBuilder();
            csv.AppendLine("Amazon Reviews CRM - Analytics Export");
            csv.AppendLine($"Export Date\t{data.ExportDate:yyyy-MM-dd HH:mm:ss}");
            csv.AppendLine($"Total Reviews\t{data.TotalReviews}");
            csv.AppendLine();
            
            csv.AppendLine("Sentiment Statistics");
            csv.AppendLine("Sentiment\tCount");
            foreach (var stat in data.SentimentStats)
            {
                csv.AppendLine($"{stat.Sentiment}\t{stat.Count}");
            }
            
            var bytes = Encoding.UTF8.GetBytes(csv.ToString());
            return File(bytes, "application/vnd.ms-excel", $"analytics_export_{DateTime.Now:yyyyMMdd}.xls");
        }
        
        private IActionResult ExportToPdf(DashboardExportData data)
        {
            // Simple text-based PDF (you can implement proper PDF generation with iTextSharp)
            var content = $@"Amazon Reviews CRM - Analytics Export
Export Date: {data.ExportDate:yyyy-MM-dd HH:mm:ss}
Total Reviews: {data.TotalReviews}

For full PDF support, please use CSV or Excel export.";
            var bytes = Encoding.UTF8.GetBytes(content);
            return File(bytes, "text/plain", $"analytics_export_{DateTime.Now:yyyyMMdd}.txt");
        }

        
    }
    
    public class DashboardExportData
    {
        public int TotalReviews { get; set; }
        public List<SentimentStatItem> SentimentStats { get; set; } = new();
        public List<LowConfidenceAlert> LowConfidenceAlerts { get; set; } = new();
        public List<HelpfulReviewItem> HelpfulReviews { get; set; } = new();
        public DateTime ExportDate { get; set; }
    }
    
    public class SentimentStatItem
    {
        public string Sentiment { get; set; } = string.Empty;
        public int Count { get; set; }
    }
    
    public class LowConfidenceAlert
    {
        public int ReviewId { get; set; } 
        public string Game { get; set; } = string.Empty;
        public string PredictedSentiment { get; set; } = string.Empty;
        public decimal ConfidenceScore { get; set; }
        public string ReviewText { get; set; } = string.Empty;
        public DateTime? ReviewDate { get; set; }
    }
    
    public class HelpfulReviewItem
    {
        public string Game { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int Votes { get; set; }
    }
}
