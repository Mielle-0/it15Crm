using Microsoft.AspNetCore.Mvc;

namespace AmazonReviewsCRM.Controllers
{
    public class ErrorController : Controller
    {
        [Route("Error/403")]
        public IActionResult AccessDenied()
        {
            // Sets the actual HTTP status code to 403
            Response.StatusCode = 403; 
            return View();
        }
    }
}