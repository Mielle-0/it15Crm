using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageModel")]
    public class ModelController : Controller
    {
        // POINT THIS TO YOUR PYTHON PROJECT'S ROOT DIRECTORY
        private readonly string _pythonDirectory = @"C:\Path\To\Your\PythonProject"; 
        
        // Use your FastAPI default port (Usually 8000 for Uvicorn)
        private readonly string _fastApiBaseUrl = "http://127.0.0.1:8000"; 
        private readonly HttpClient _httpClient;

        public ModelController()
        {
            _httpClient = new HttpClient();
        }

        // GET: /Model
        public IActionResult Index()
        {
            var metrics = new { Version = "v1.2.3", Precision = 0.87, Recall = 0.82, F1 = 0.845 };
            return View(metrics);
        }

        // POST: /Model/Upload
        [HttpPost]
        public async Task<IActionResult> Upload(IFormFile modelFile)
        {
            if (modelFile != null && modelFile.Length > 0)
            {
                // Ensure we save it inside the 'models' subdirectory where FastAPI looks for it
                // We use the uploaded file's original name so it automatically overwrites logreg_model.joblib or tfidf_vectorizer.joblib
                string targetDir = Path.Combine(_pythonDirectory, "models");
                string filePath = Path.Combine(targetDir, modelFile.FileName);

                // Save the file
                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    await modelFile.CopyToAsync(stream);
                }

                // Tell FastAPI to drop the old model from memory and load the new one!
                try
                {
                    await _httpClient.PostAsync($"{_fastApiBaseUrl}/reload", null);
                    TempData["Message"] = $"✅ Model '{modelFile.FileName}' uploaded and deployed to FastAPI successfully!";
                }
                catch
                {
                    TempData["Message"] = $"⚠️ File saved, but failed to ping FastAPI for reload. Is Uvicorn running?";
                }
            }
            else
            {
                TempData["Message"] = "⚠️ Please select a file before uploading.";
            }

            return RedirectToAction("Index");
        }

        // POST: /Model/Test
        [HttpPost]
        public async Task<IActionResult> Test(string sampleText)
        {
            if (string.IsNullOrWhiteSpace(sampleText))
                return Json(new { error = "Text is required" });

            try
            {
                // Wrap the input in a list to match your FastAPI 'list[ReviewRequest]' schema
                var payload = new[] { 
                    new { review_id = 999, text = sampleText } 
                };
                
                var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                
                // Ping your FastAPI predict route
                var response = await _httpClient.PostAsync($"{_fastApiBaseUrl}/predict", content);
                response.EnsureSuccessStatusCode();

                var resultString = await response.Content.ReadAsStringAsync();
                
                // Parse the JSON array FastAPI sends back
                using (JsonDocument doc = JsonDocument.Parse(resultString))
                {
                    var firstResult = doc.RootElement[0];
                    
                    // Map FastAPI's keys back to the keys your frontend JS is expecting
                    var mappedResult = new
                    {
                        Text = sampleText,
                        Prediction = firstResult.GetProperty("predicted_sentiment").GetString(),
                        Confidence = firstResult.GetProperty("confidence").GetDouble()
                    };

                    return Json(mappedResult);
                }
            }
            catch (System.Exception ex)
            {
                return Json(new { error = "Failed to connect to FastAPI. Make sure 'uvicorn app:app --reload' is running.", details = ex.Message });
            }
        }
    }
}