using AmazonReviewsCRM.Data;
using AmazonReviewsCRM.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmazonReviewsCRM.Services;

namespace AmazonReviewsCRM.Controllers
{
    public class AuthController : Controller
    {
        private readonly AppDbContext _db;
        private readonly IConfiguration _config;
        private readonly GoogleCaptchaConfig _recaptcha;
        private readonly ILogger<DashboardController> _logger;
        private readonly IMemoryCache _cache; 
        private readonly IEmailService _emailService;

        public AuthController(AppDbContext db, IConfiguration config, 
                IOptions<GoogleCaptchaConfig> recaptchaOptions, 
                ILogger<DashboardController> logger,
                IMemoryCache cache,
                IEmailService emailService)
        {
            _db = db;
            _config = config;
            _recaptcha = recaptchaOptions.Value;
            _logger = logger;
            _cache = cache; 
            _emailService = emailService;
        }

        [HttpPost]
        [ValidateAntiForgeryToken] 
        public async Task<IActionResult> Login(string email, string password, string rememberme)
        {
            // Redirects to Dashboard if user already logged in
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction("Index", "Dashboard");

            // Temporarily bypass captcha for testing
            var captchaVerified = true;
            
            // Uncomment when ready:
            // var captchaVerified = await VerifyCaptcha(captchaToken);

            if (!captchaVerified)
            {
                // 4. Set the error message and return the view
                ViewBag.ErrorMessage = "CAPTCHA verification failed. Please try again.";
                return View("~/Views/Home/Index.cshtml"); // Adjust path to wherever your login view is!
            }

            var user = await _db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Email == email && u.Active);

            var hashedInput = PasswordHelper.HashPassword(password);

            if (user == null || !string.Equals(user.PasswordHash, hashedInput, StringComparison.OrdinalIgnoreCase))
            {
                ViewBag.ErrorMessage = "Invalid email or password.";
                return View("~/Views/Home/Index.cshtml");
            }
            _logger.LogInformation("Has user, going to claims");

            // If the user is a Game Dev, fetch their assigned games immediately
            if (user.Role == "Game Developer") 
            {
                var authorizedGameIds = await _db.DeveloperGames
                    .Where(dg => dg.UserId == user.UserId)
                    .Select(dg => dg.GameId)
                    .ToListAsync();

                // Store in cache using the EXACT same key the controllers use
                string cacheKey = $"AssignedGames_User_{user.UserId}";
                var cacheOptions = new MemoryCacheEntryOptions()
                    .SetSlidingExpiration(TimeSpan.FromMinutes(30));

                _cache.Set(cacheKey, authorizedGameIds, cacheOptions);
                _logger.LogInformation($"Pre-warmed {authorizedGameIds.Count} assigned games for Dev {user.UserId}");
            }

            // Standard ASP.NET Core Cookie Authentication
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new Claim(ClaimTypes.Email, user.Email!),
                new Claim(ClaimTypes.Role, user.Role ?? "user"),
                new Claim(ClaimTypes.Name, user.Name ?? "")
            };

            _logger.LogInformation("CLaims initilized");

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var authProperties = new AuthenticationProperties
            {
                // If the user checked the "Remember Me" box, persist the cookie
                IsPersistent = !string.IsNullOrEmpty(rememberme) && rememberme == "on",
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14)
            };
            
            _logger.LogInformation("Signing in...");

            // Sign the user in 
            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme, 
                new ClaimsPrincipal(claimsIdentity), 
                authProperties);

            return RedirectToAction("Index", "Dashboard"); 
        }

        [HttpGet]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Index", "Home");
        }

        [HttpGet]
        public IActionResult ForgotPassword()
        {
            return View(); 
        }

        [HttpPost]
        public async Task<IActionResult> ForgotPassword(string email)
        {
            if (string.IsNullOrEmpty(email)) return View();

            // 1. Look up the user by email in your database here
            // 2. Generate a secure token (using Identity or a custom GUID)
            string resetToken = Guid.NewGuid().ToString(); 
            
            // 3. Create the reset URL (pointing back to your app)
            var resetLink = Url.Action("ResetPassword", "Auth", 
                new { email = email, token = resetToken }, Request.Scheme);

            // 4. Draft the email
            string subject = "Reset Your Password";
            string body = $@"
                <h3>Password Reset Request</h3>
                <p>We received a request to reset your password.</p>
                <p>Click the link below to set a new password:</p>
                <a href='{resetLink}'>Reset Password</a>
                <p>If you didn't request this, you can safely ignore this email.</p>
            ";

            // 5. Fire it off to Mailpit!
            await _emailService.SendEmailAsync(email, subject, body);

            // Show a success message to the user
            ViewBag.Message = "If that email exists, a reset link has been sent!";
            return View("ForgotPasswordConfirmation"); 
        }
    }



    public class ReCaptchaResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        [JsonPropertyName("challenge_ts")]
        public DateTime ChallengeTimeStamp { get; set; }

        [JsonPropertyName("hostname")]
        public string? Hostname { get; set; }

        [JsonPropertyName("error-codes")]
        public string[]? ErrorCodes { get; set; }
    }

}
