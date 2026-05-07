namespace AmazonReviewsCRM.Models
{
    public class InsightAlertViewModel
    {
        public string Category { get; set; } // e.g., Technical, PR, System
        public string Severity { get; set; } // e.g., Critical, Warning, Info
        public string GameName { get; set; }
        public string Message { get; set; }
        public string IconClass { get; set; } // For the avatar-style icon
    }
}