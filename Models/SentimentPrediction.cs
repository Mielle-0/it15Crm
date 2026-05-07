using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace AmazonReviewsCRM.Models
{
    public class SentimentPrediction
    {
        [JsonProperty("review_id")]
        public int ReviewId { get; set; }

        [JsonProperty("predicted_sentiment")]
        public string PredictedSentiment { get; set; } = string.Empty;

        [JsonProperty("confidence")]
        public decimal Confidence { get; set; }
    }

}