using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using AmazonReviewsCRM.Models; 
using AmazonReviewsCRM.Data;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Claims;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageAlerts")]
    public class AlertsController : Controller
    {
        // 1. Inject your database context
        private readonly AppDbContext _context; 

        public AlertsController(AppDbContext context)
        {
            _context = context;
        }

        // Helper to get the logged-in User's ID
        private int GetCurrentUserId()
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(userIdString, out int userId)) return userId;
            return 0;
        }

        // 2. Change to async Task<IActionResult> to handle database calls
        // GET: /Alerts
        public async Task<IActionResult> Index(int page = 1)
        {
            var alerts = new List<InsightAlertViewModel>();
            int userId = GetCurrentUserId();
            
            // Check if user is an Admin (Change "Admin" to your actual master role name if different)
            bool isAdmin = User.IsInRole("System Administrator"); 

            // 1. Get the developer's assigned games (if they aren't an admin)
            var developerGameIds = new List<int>();
            if (!isAdmin)
            {
                developerGameIds = await _context.DeveloperGames
                    .Where(dg => dg.UserId == userId)
                    .Select(dg => dg.GameId)
                    .ToListAsync();

                // If they are a developer but have zero games assigned, return early with an empty list
                if (!developerGameIds.Any())
                {
                    ViewBag.CurrentPage = 1;
                    ViewBag.TotalPages = 1;
                    return View(alerts);
                }
            }

            // -------------------------------------------------------------------------
            // SYSTEM ALERT: Low Confidence AI Predictions
            // -------------------------------------------------------------------------
            // We join Reviews with ReviewSentiments so we can filter by the Developer's GameIds
            var lowConfidenceCount = await _context.Reviews
                .Where(r => isAdmin || developerGameIds.Contains(r.GameId))
                .Join(_context.ReviewSentiments, 
                      r => r.ReviewId, 
                      rs => rs.ReviewId, 
                      (r, rs) => rs.ConfidenceScore)
                .CountAsync(score => score != null && score < 0.5m);

            if (lowConfidenceCount > 0)
            {
                alerts.Add(new InsightAlertViewModel
                {
                    Category = "System",
                    Severity = "Warning",
                    GameName = isAdmin ? "Global System" : "My Assigned Games",
                    IconClass = "fa-robot",
                    Message = $"AI Model flagged {lowConfidenceCount} reviews with low sentiment confidence (< 50%)."
                });
            }

            // -------------------------------------------------------------------------
            // PR ALERT: Games with mostly Negative Sentiment
            // -------------------------------------------------------------------------
            var negativeGames = await _context.Games
                .Where(g => isAdmin || developerGameIds.Contains(g.GameId)) // FILTER ADDED HERE
                .Select(g => new
                {
                    GameName = g.AppName,
                    TotalReviews = _context.Reviews.Count(r => r.GameId == g.GameId),
                    NegativeReviews = _context.Reviews
                        .Where(r => r.GameId == g.GameId)
                        .Join(_context.ReviewSentiments, 
                              r => r.ReviewId, 
                              rs => rs.ReviewId, 
                              (r, rs) => rs.PredictedSentiment)
                        .Count(sentiment => sentiment == "Negative")
                })
                .Where(g => g.TotalReviews > 10 && ((double)g.NegativeReviews / g.TotalReviews) > 0.60) 
                .ToListAsync();

            foreach (var game in negativeGames)
            {
                alerts.Add(new InsightAlertViewModel
                {
                    Category = "PR",
                    Severity = "Critical",
                    GameName = game.GameName,
                    IconClass = "fa-bullhorn",
                    Message = $"High negative sentiment detected: {game.NegativeReviews} out of {game.TotalReviews} reviews are tagged as 'Negative'."
                });
            }

            // -------------------------------------------------------------------------
            // TECHNICAL ALERT: Keywords like 'Crash' or 'Bug'
            // -------------------------------------------------------------------------
            var crashReports = await _context.Reviews
                .Where(r => isAdmin || developerGameIds.Contains(r.GameId)) // FILTER ADDED HERE
                .Where(r => r.ReviewText != null && 
                           (r.ReviewText.Contains("crash") || 
                            r.ReviewText.Contains("bug") || 
                            r.ReviewText.Contains("broken")))
                .GroupBy(r => r.GameId)
                .Select(g => new { 
                    GameId = g.Key, 
                    Count = g.Count() 
                })
                .Where(g => g.Count > 5)
                .Join(_context.Games, 
                      report => report.GameId, 
                      game => game.GameId, 
                      (report, game) => new { 
                          GameName = game.AppName, 
                          IssueCount = report.Count 
                      })
                .ToListAsync();

            foreach (var report in crashReports)
            {
                alerts.Add(new InsightAlertViewModel
                {
                    Category = "Technical",
                    Severity = "Warning",
                    GameName = report.GameName,
                    IconClass = "fa-bug",
                    Message = $"{report.IssueCount} reviews explicitly mention technical issues ('crash', 'bug', 'broken')."
                });
            }

            // Pagination Logic
            alerts = alerts.OrderBy(a => a.Severity == "Critical" ? 0 : a.Severity == "Warning" ? 1 : 2).ToList();

            int pageSize = 10; 
            int totalAlerts = alerts.Count;
            int totalPages = (int)Math.Ceiling(totalAlerts / (double)pageSize);

            if (page < 1) page = 1;
            if (totalPages > 0 && page > totalPages) page = totalPages;

            var pagedAlerts = alerts.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            ViewBag.CurrentPage = page;
            ViewBag.TotalPages = totalPages;

            return View(pagedAlerts);
        }
        
    }
}