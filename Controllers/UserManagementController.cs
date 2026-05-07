using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization; 
using Microsoft.AspNetCore.Mvc;
using AmazonReviewsCRM.Data;
using AmazonReviewsCRM.Models;

namespace AmazonReviewsCRM.Controllers
{
    [Authorize(Policy = "ManageUsers")]
    public class UserManagementController : Controller
    {
        private readonly AppDbContext _context;

        public UserManagementController(AppDbContext context)
        {
            _context = context;
        }

        // GET: /UserManagement
        public async Task<IActionResult> Index(string searchString)
        {
            // Pass the search string back to the view so the input retains the text
            ViewData["CurrentFilter"] = searchString;

            // Start with an IQueryable so we don't fetch everything at once
            var usersQuery = _context.Users.AsNoTracking().AsQueryable();

            // Apply search filter if one exists
            if (!string.IsNullOrEmpty(searchString))
            {
                usersQuery = usersQuery.Where(u => 
                    u.Name.Contains(searchString) || 
                    u.Email.Contains(searchString));
            }

            var users = await usersQuery.ToListAsync();
            return View(users);
        }

        // GET: /UserManagement/GetUser/5 (Used by AJAX to populate the Edit Modal)
        [HttpGet]
        public async Task<IActionResult> GetUser(int id)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == id);
            if (user == null) return Json(new { success = false, message = "User not found" });
            
            // Return the user data (excluding the password hash for security)
            return Json(new { 
                success = true, 
                user = new { user.UserId, user.Name, user.Email, user.Role, user.Active } 
            });
        }

        // POST: /UserManagement/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(User user)
        {
            // Make sure we don't fail ModelState on a missing password hash since we are hardcoding it
            ModelState.Remove("PasswordHash"); 

            if (ModelState.IsValid)
            {
                // Hardcode password for new users per requirements
                user.PasswordHash = PasswordHelper.HashPassword("asd123");
                _context.Add(user);
                await _context.SaveChangesAsync();
                
                return Json(new { success = true, message = "User created successfully." });
            }
            
            return Json(new { success = false, message = "Please ensure all required fields are filled out correctly." });
        }

        // POST: /UserManagement/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, User user)
        {
            if (id != user.UserId) return Json(new { success = false, message = "Bad Request" });

            // Fetch the existing user from the database
            var existingUser = await _context.Users.FindAsync(id);
            if (existingUser == null) return Json(new { success = false, message = "User not found." });

            try
            {
                // IMPORTANT: Only map the fields that are allowed to be edited!
                // We purposefully ignore user.Name and user.Email from the incoming payload.
                existingUser.Role = user.Role;
                existingUser.Active = user.Active;
                
                await _context.SaveChangesAsync();
                return Json(new { success = true, message = "User updated successfully." });
            }
            catch (DbUpdateConcurrencyException)
            {
                return Json(new { success = false, message = "A database error occurred." });
            }
        }

        // POST: /UserManagement/Delete/5
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var user = await _context.Users.FindAsync(id);
            if (user != null)
            {
                _context.Users.Remove(user);
                await _context.SaveChangesAsync();
                return Json(new { success = true, message = "User deleted successfully." });
            }
            return Json(new { success = false, message = "User not found." });
        }
    }
}