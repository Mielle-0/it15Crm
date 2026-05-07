using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore; 
using System;
using System.Text;
using System.Threading.Tasks;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using AmazonReviewsCRM.Data; 
using AmazonReviewsCRM.Models;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageReports")]
    public class ReportsController : Controller
    {
        private readonly AppDbContext _context; // Updated to your context

        public ReportsController(AppDbContext context)
        {
            _context = context;
        }
        // GET: /Reports
        public IActionResult Index()
        {
            return View();
        }

        // POST: /Reports/Generate
        [HttpPost]
        public async Task<IActionResult> Generate(string reportType, string format, DateTime startDate, DateTime endDate)
        {
            if (string.IsNullOrEmpty(reportType) || string.IsNullOrEmpty(format))
            {
                TempData["Message"] = "Error: Report Type and Format are required.";
                return RedirectToAction(nameof(Index));
            }

            string fileName = $"{reportType}_{startDate:yyyyMMdd}_to_{endDate:yyyyMMdd}";

            switch (format.ToUpper())
            {
                case "CSV":
                    // 2. Await the async CSV generation
                    return await GenerateCsvReportAsync(reportType, fileName, startDate, endDate);

                case "EXCEL":
                    TempData["Message"] = $"Excel generation pending library installation. Requested: {reportType}";
                    return RedirectToAction(nameof(Index));

                case "PDF":
                    // Set the free community license
                    QuestPDF.Settings.License = LicenseType.Community;
                    return await GeneratePdfReportAsync(reportType, fileName, startDate, endDate);

                default:
                    TempData["Message"] = "Invalid format selected.";
                    return RedirectToAction(nameof(Index));
            }
        }

        // --- Helper Methods ---

        private async Task<FileResult> GenerateCsvReportAsync(string reportType, string fileName, DateTime startDate, DateTime endDate)
        {
            var builder = new StringBuilder();

            if (reportType == "MLAccuracy")
            {
                builder.AppendLine("ReviewId,Game,OriginalText,AIPrediction,AIConfidence");

                // Query ReviewSentiment, join Review, join Game
                var data = await _context.ReviewSentiments
                    .Include(s => s.Review)
                        .ThenInclude(r => r.Game)
                    .Where(s => s.Review.ReviewDate >= startDate && s.Review.ReviewDate <= endDate)
                    // Note: Update "ConfidenceScore" / "IsMisclassified" to match your actual model properties
                    .Where(s => s.ConfidenceScore < 50) 
                    .ToListAsync();

                foreach (var item in data)
                {
                    string cleanText = item.Review?.ReviewText?.Replace("\"", "\"\"") ?? "";
                    string gameName = item.Review?.Game?.AppName?.Replace("\"", "\"\"") ?? "Unknown";

                    builder.AppendLine($"{item.ReviewId},\"{gameName}\",\"{cleanText}\",{item.PredictedSentiment},{item.ConfidenceScore}");
                }
            }
            else if (reportType == "SentimentSummary")
            {
                builder.AppendLine("Metric,Value,Percentage");

                // Base query on ReviewSentiments for counting
                var baseSentimentQuery = _context.ReviewSentiments
                    .Where(s => s.Review.ReviewDate >= startDate && s.Review.ReviewDate <= endDate);

                var total = await baseSentimentQuery.CountAsync();
                
                if (total > 0)
                {
                    // Note: Update "PredictedSentiment" to match your actual string or Enum
                    var positive = await baseSentimentQuery.CountAsync(s => s.PredictedSentiment == "Positive");
                    var negative = await baseSentimentQuery.CountAsync(s => s.PredictedSentiment == "Negative");
                    var neutral = await baseSentimentQuery.CountAsync(s => s.PredictedSentiment == "Neutral");

                    builder.AppendLine($"Total Analyzed Sentiments,{total},100%");
                    builder.AppendLine($"Positive,{positive},{(positive * 100.0 / total):F1}%");
                    builder.AppendLine($"Negative,{negative},{(negative * 100.0 / total):F1}%");
                    builder.AppendLine($"Neutral,{neutral},{(neutral * 100.0 / total):F1}%");
                }
                else
                {
                    builder.AppendLine("Total Analyzed Sentiments,0,0%");
                }
            }
            else if (reportType == "HighImpactOutliers")
            {
                // Replaced "Upvotes" with "ReviewLength" in the header
                builder.AppendLine("ReviewId,Game,ReviewLength,Sentiment,ReviewSnippet");

                var data = await _context.ReviewSentiments
                    .Include(s => s.Review)
                        .ThenInclude(r => r.Game)
                    .Where(s => s.Review.ReviewDate >= startDate && s.Review.ReviewDate <= endDate)
                    .Where(s => s.PredictedSentiment == "Negative")
                    // Sort by the length of the review text to find the most detailed, high-effort complaints
                    .OrderByDescending(s => s.Review.ReviewText.Length) 
                    .Take(100)
                    .ToListAsync();

                foreach (var item in data)
                {
                    string gameName = item.Review?.Game?.AppName?.Replace("\"", "\"\"") ?? "Unknown";
                    string cleanText = item.Review?.ReviewText?.Replace("\"", "\"\"") ?? "";
                    string snippet = cleanText.Length > 80 ? cleanText.Substring(0, 77) + "..." : cleanText;
                    
                    // Grab the length instead of upvotes
                    int length = item.Review?.ReviewText?.Length ?? 0;

                    builder.AppendLine($"{item.ReviewId},\"{gameName}\",{length},{item.PredictedSentiment},\"{snippet}\"");
                }
            }

            var bytes = Encoding.UTF8.GetBytes(builder.ToString());
            var resultWithBOM = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray();

            return File(resultWithBOM, "text/csv", $"{fileName}.csv");
        }

        private async Task<FileResult> GeneratePdfReportAsync(string reportType, string fileName, DateTime startDate, DateTime endDate)
        {
            // 1. Setup variables to hold our data (we must await DB queries before drawing the PDF)
            int total = 0, positive = 0, negative = 0, neutral = 0;
            var tableData = new List<ReviewSentiment>();

            // 2. Fetch the correct data based on the Report Type
            var baseQuery = _context.ReviewSentiments
                .Include(s => s.Review)
                    .ThenInclude(r => r.Game)
                .Where(s => s.Review.ReviewDate >= startDate && s.Review.ReviewDate <= endDate);

            if (reportType == "SentimentSummary")
            {
                total = await baseQuery.CountAsync();
                positive = await baseQuery.CountAsync(s => s.PredictedSentiment == "Positive");
                negative = await baseQuery.CountAsync(s => s.PredictedSentiment == "Negative");
                neutral = await baseQuery.CountAsync(s => s.PredictedSentiment == "Neutral");
            }
            else if (reportType == "MLAccuracy")
            {
                tableData = await baseQuery
                    .Where(s => s.ConfidenceScore < 50)
                    .ToListAsync();
            }
            else if (reportType == "HighImpactOutliers")
            {
                tableData = await baseQuery
                    .Where(s => s.PredictedSentiment == "Negative")
                    .OrderByDescending(s => s.Review.ReviewText.Length) // Using Length for high-effort outliers
                    .Take(100)
                    .ToListAsync();
            }

            // 3. Draw the PDF Document
            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(10));

                    // Header
                    page.Header().PaddingBottom(1, Unit.Centimetre).Column(c =>
                    {
                        c.Item().Text($"{reportType} Report").SemiBold().FontSize(20).FontColor(Colors.Blue.Darken2);
                        c.Item().Text($"Date Range: {startDate:MMM dd, yyyy} to {endDate:MMM dd, yyyy}").FontSize(12).FontColor(Colors.Grey.Medium);
                    });

                    // Content (Branching the table layout based on the report type)
                    page.Content().Table(table =>
                    {
                        // --- SENTIMENT SUMMARY TABLE ---
                        if (reportType == "SentimentSummary")
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn();
                                columns.ConstantColumn(100);
                                columns.ConstantColumn(100);
                            });

                            table.Header(header =>
                            {
                                header.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(5).Text("Metric").SemiBold();
                                header.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(5).Text("Value").SemiBold();
                                header.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(5).Text("Percentage").SemiBold();
                            });

                            void AddRow(string metric, int val, string percentage)
                            {
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Text(metric);
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Text(val.ToString());
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Text(percentage);
                            }

                            AddRow("Total Analyzed Sentiments", total, "100%");
                            AddRow("Positive", positive, total > 0 ? $"{(positive * 100.0 / total):F1}%" : "0%");
                            AddRow("Negative", negative, total > 0 ? $"{(negative * 100.0 / total):F1}%" : "0%");
                            AddRow("Neutral", neutral, total > 0 ? $"{(neutral * 100.0 / total):F1}%" : "0%");
                        }

                        // --- ML ACCURACY TABLE ---
                        else if (reportType == "MLAccuracy")
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(60);  // ID
                                columns.RelativeColumn(2);   // Game
                                columns.ConstantColumn(80);  // Prediction
                                columns.ConstantColumn(80);  // Confidence
                            });

                            table.Header(header =>
                            {
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Review ID").SemiBold();
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Game").SemiBold();
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Prediction").SemiBold();
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Confidence").SemiBold();
                            });

                            foreach (var item in tableData)
                            {
                                string gameName = item.Review?.Game?.AppName ?? "Unknown";
                                
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(item.ReviewId.ToString());
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(gameName);
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(item.PredictedSentiment);
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text($"{item.ConfidenceScore:F1}%");
                            }
                        }

                        // --- HIGH IMPACT OUTLIERS TABLE ---
                        else if (reportType == "HighImpactOutliers")
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(2); // Game
                                columns.ConstantColumn(60); // Length
                                columns.RelativeColumn(5); // Snippet
                            });

                            table.Header(header =>
                            {
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Game").SemiBold();
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Length").SemiBold();
                                header.Cell().BorderBottom(1).PaddingBottom(5).Text("Review Snippet").SemiBold();
                            });

                            foreach (var item in tableData)
                            {
                                string gameName = item.Review?.Game?.AppName ?? "Unknown";
                                string text = item.Review?.ReviewText ?? "";
                                string snippet = text.Length > 100 ? text.Substring(0, 97) + "..." : text;
                                int length = text.Length;

                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(gameName);
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(length.ToString());
                                table.Cell().PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten4).Text(snippet).Italic();
                            }
                        }
                    });

                    // Footer
                    page.Footer().AlignCenter().Text(x =>
                    {
                        x.Span("Page ");
                        x.CurrentPageNumber();
                        x.Span(" of ");
                        x.TotalPages();
                    });
                });
            });

            // 4. Compile and return
            var pdfBytes = document.GeneratePdf();
            return File(pdfBytes, "application/pdf", $"{fileName}.pdf");
        }
    }
}