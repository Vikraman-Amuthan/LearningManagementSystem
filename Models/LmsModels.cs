using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace LearningManagementSystem.Models
{
    public class ApplicationUser : IdentityUser
    {
        [Required]
        public string FullName { get; set; } = string.Empty;
    }

    public class Course
    {
        public int Id { get; set; }
        [Required]
        public string Title { get; set; } = string.Empty;
        [Required]
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = "Engineering";
        public string ThumbnailUrl { get; set; } = "/images/college_bg.png";
        public bool IsCourseCompleted { get; set; } = false;

        public string InstructorId { get; set; } = string.Empty;
        public ApplicationUser? Instructor { get; set; }

        public ICollection<Lesson> Lessons { get; set; } = new List<Lesson>();
        public ICollection<Enrollment> Enrollments { get; set; } = new List<Enrollment>();
    }

    public class Lesson
    {
        public int Id { get; set; }
        public int CourseId { get; set; }
        public Course? Course { get; set; }

        [Required]
        public string Title { get; set; } = string.Empty;
        public string? ContentDescription { get; set; } = string.Empty;
        public string FileType { get; set; } = "Video"; // Video, Document, Assessment
        public string? FileUrl { get; set; }
        public int OrderIndex { get; set; }

        public bool HasAssessment { get; set; } = false;
        public int MaxMarks { get; set; } = 0;

        public ICollection<AssessmentQuestion> Questions { get; set; } = new List<AssessmentQuestion>();
    }

    public class AssessmentQuestion
    {
        public int Id { get; set; }
        public int LessonId { get; set; }
        public Lesson? Lesson { get; set; }

        [Required]
        public string QuestionText { get; set; } = string.Empty;
        public string OptionA { get; set; } = string.Empty;
        public string OptionB { get; set; } = string.Empty;
        public string OptionC { get; set; } = string.Empty;
        public string OptionD { get; set; } = string.Empty;
        public string CorrectOption { get; set; } = "A"; // "A", "B", "C", or "D"
        public int Marks { get; set; } = 5;
    }

    public class Enrollment
    {
        public int Id { get; set; }
        public int CourseId { get; set; }
        public Course? Course { get; set; }

        public string StudentId { get; set; } = string.Empty;
        public ApplicationUser? Student { get; set; }

        public DateTime EnrolledDate { get; set; } = DateTime.UtcNow;
        public bool IsCompleted { get; set; } = false;
        public DateTime? CompletedDate { get; set; }
        public string? CertificateCode { get; set; }
    }

    public class LessonProgress
    {
        public int Id { get; set; }
        public string StudentId { get; set; } = string.Empty;
        public ApplicationUser? Student { get; set; }

        public int LessonId { get; set; }
        public Lesson? Lesson { get; set; }

        public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
        public int? AssessmentScore { get; set; }
    }
}