using LearningManagementSystem.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LearningManagementSystem.Data
{
    public static class DbSeeder
    {
        public static async Task SeedRolesAndUsersAsync(IServiceProvider serviceProvider)
        {
            var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
            var userManager = serviceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roleManager = serviceProvider.GetRequiredService<RoleManager<IdentityRole>>();

            await context.Database.MigrateAsync();

            string[] roles = { "Admin", "Instructor", "Student" };
            foreach (var role in roles)
            {
                if (!await roleManager.RoleExistsAsync(role))
                {
                    await roleManager.CreateAsync(new IdentityRole(role));
                }
            }

            // Default Faculty Account
            var facultyEmail = "faculty@kiot.ac.in";
            var facultyUser = await userManager.FindByEmailAsync(facultyEmail);
            if (facultyUser == null)
            {
                facultyUser = new ApplicationUser
                {
                    UserName = facultyEmail,
                    Email = facultyEmail,
                    FullName = "Vikraman A",
                    EmailConfirmed = true
                };
                await userManager.CreateAsync(facultyUser, "Kiot@123");
                await userManager.AddToRolesAsync(facultyUser, new[] { "Instructor", "Admin" });
            }

            // Remove pre-seeded dummy student@kiot.ac.in so it does not create a duplicate student entry
            var dummyStudent = await userManager.FindByEmailAsync("student@kiot.ac.in");
            if (dummyStudent != null)
            {
                var dummyEnrollments = context.Enrollments.Where(e => e.StudentId == dummyStudent.Id);
                var dummyProgress = context.LessonProgresses.Where(lp => lp.StudentId == dummyStudent.Id);
                context.LessonProgresses.RemoveRange(dummyProgress);
                context.Enrollments.RemoveRange(dummyEnrollments);
                await context.SaveChangesAsync();
                await userManager.DeleteAsync(dummyStudent);
            }

            // Deduplicate any duplicate enrollments for the same StudentId + CourseId
            var allEnrollments = await context.Enrollments.OrderBy(e => e.Id).ToListAsync();
            var duplicates = allEnrollments
                .GroupBy(e => new { e.CourseId, e.StudentId })
                .SelectMany(g => g.Skip(1))
                .ToList();

            if (duplicates.Any())
            {
                context.Enrollments.RemoveRange(duplicates);
                await context.SaveChangesAsync();
            }
        }
    }
}