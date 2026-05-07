using Microsoft.EntityFrameworkCore;
using AmazonReviewsCRM.Data;
using Microsoft.AspNetCore.Identity;
using AmazonReviewsCRM.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using AmazonReviewsCRM.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

// Register Connection String
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
           .EnableSensitiveDataLogging()
           .EnableDetailedErrors()
           .LogTo(Console.WriteLine, LogLevel.Information)
);

// Register reCaptcha Keys
builder.Services.Configure<GoogleCaptchaConfig>(
    builder.Configuration.GetSection("GoogleReCaptcha"));

// Register Cookie Authentication
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
})
// Cookie settings
.AddCookie(options =>
{
    options.LoginPath = "/"; 
    options.AccessDeniedPath = "/Error/403"; 
    options.ExpireTimeSpan = TimeSpan.FromDays(30); 
    options.Cookie.Name = "AmazonCRMAuth"; 
    options.Cookie.HttpOnly = true; 
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; 
    options.Cookie.SameSite = SameSiteMode.Lax;
})
// JWT settings
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "your-app",
        ValidAudience = builder.Configuration["Jwt:Issuer"] ?? "your-app",
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"] ?? "super_secret_dev_key"))
    };
});


builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("ManageUsers", policy => 
        policy.RequireRole("System Administrator"));
    
    options.AddPolicy("ManageModel", policy => 
        policy.RequireRole("Data Analyst", "System Administrator"));
    
    options.AddPolicy("ManageGames", policy => 
        policy.RequireRole("Game Developer"));
    
    options.AddPolicy("ManageReports", policy => 
        policy.RequireRole("Stakeholder", "Marketing Manager", "Data Analyst"));
    
    options.AddPolicy("ManageTrends", policy => 
        policy.RequireRole("Stakeholder", "Marketing Manager", "Data Analyst"));

    options.AddPolicy("ManageReviews", policy => 
        policy.RequireRole("Customer Support", "Game Developer", "Data Analyst"));

    options.AddPolicy("ManageAlerts", policy => 
        policy.RequireRole("Customer Support", "Game Developer", "Marketing Manager", "System Administrator"));
});

builder.Services.AddHttpClient();
builder.Services.AddMemoryCache();

// Register Email Service
builder.Services.AddTransient<IEmailService, EmailService>();


var app = builder.Build();

// Configure the HTTP request pipeline.
// if (!app.Environment.IsDevelopment())
// {
//     app.UseExceptionHandler("/Home/Error");
//     app.UseHsts();
// }

// app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication(); 
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
