using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AmazonReviewsCRM.Models
{
    public class DeveloperGame
    {
        [Key]
        [Column("assignment_id")]
        public int AssignmentId { get; set; }

        [Column("user_id")]
        public int UserId { get; set; }

        [Column("game_id")]
        public int GameId { get; set; }

        [Column("assigned_date")]
        public DateTime AssignedDate { get; set; } = DateTime.Now;

        public User User { get; set; }
        public Game Game { get; set; }
    }
}