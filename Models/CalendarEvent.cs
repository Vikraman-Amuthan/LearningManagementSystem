using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LearningManagementSystem.Models
{
    public class CalendarEvent
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string Title { get; set; } = string.Empty;

        // "Opens", "Closes", "Assessment", or "Event"
        public string EventType { get; set; } = "Assessment";

        public string? Description { get; set; }

        public DateTime EventDate { get; set; }

        public DateTime? OpenDateTime { get; set; }

        public DateTime? CloseDateTime { get; set; }

        public int TimeLimitMinutes { get; set; } = 30;

        public int PassPercentage { get; set; } = 50;

        public int? CourseId { get; set; }

        [ForeignKey("CourseId")]
        public Course? Course { get; set; }

        public int? LessonId { get; set; }

        [ForeignKey("LessonId")]
        public Lesson? Lesson { get; set; }

        public string CreatedByName { get; set; } = string.Empty;
    }
}