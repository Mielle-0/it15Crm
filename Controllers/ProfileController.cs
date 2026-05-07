using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using AmazonReviewsCRM.Data;
using AmazonReviewsCRM.Models;
using System.Threading.Tasks;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize]
    public class ProfileController : Controller
    {
        private readonly AppDbContext _context;

        public ProfileController(AppDbContext context)
        {
            _context = context;
        }

        // GET: Loads the profile page
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            
            if (!int.TryParse(userIdString, out int userId))
            {
                return RedirectToAction("Index", "Home");
            }

            var userProfile = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId);

            if (userProfile == null)
            {
                return NotFound("User profile not found.");
            }

            return View(userProfile);
        }

        // POST: Saves the allowed changes
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string Name, string Email, string? NewPassword, string? ConfirmPassword)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdString, out int userId))
            {
                return RedirectToAction("Index", "Home");
            }

            var dbUser = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (dbUser == null) return NotFound();

            bool hasChanges = false;

            // 1. Check if Name changed
            if (!string.Equals(dbUser.Name, Name))
            {
                dbUser.Name = Name;
                hasChanges = true;
            }

            // 2. Check if Email changed
            if (!string.Equals(dbUser.Email, Email))
            {
                dbUser.Email = Email;
                hasChanges = true;
            }

            // 3. Check if user is attempting to change their password
            if (!string.IsNullOrEmpty(NewPassword) || !string.IsNullOrEmpty(ConfirmPassword))
            {
                // Ensure both password fields are filled out
                if (string.IsNullOrEmpty(NewPassword) || string.IsNullOrEmpty(ConfirmPassword))
                {
                    TempData["ErrorMessage"] = "To change your password, you must fill out both password fields.";
                    return RedirectToAction("Index");
                }

                if (NewPassword != ConfirmPassword)
                {
                    TempData["ErrorMessage"] = "New passwords do not match.";
                    return RedirectToAction("Index");
                }

                // Hash and update to the new password using your helper
                dbUser.PasswordHash = PasswordHelper.HashPassword(NewPassword);
                hasChanges = true;
            }

            // 4. Save only if something was actually updated
            if (hasChanges)
            {
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Your profile has been updated successfully!";
            }
            else
            {
                TempData["SuccessMessage"] = "No changes were made to your profile.";
            }

            return RedirectToAction("Index");
        }
    }
}