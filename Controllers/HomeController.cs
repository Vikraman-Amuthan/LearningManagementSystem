using LearningManagementSystem.Data;
using LearningManagementSystem.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LearningManagementSystem.Controllers
{
    public class HomeController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;

        public HomeController(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
        {
            _context = context;
            _userManager = userManager;
        }

        public async Task<IActionResult> Index()
        {
            var query = _context.Courses
                .Include(c => c.Instructor)
                .Include(c => c.Lessons)
                .Include(c => c.Enrollments)
                .AsQueryable();

            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                var currentUserId = _userManager.GetUserId(User);

                if (User.IsInRole("Admin"))
                {
                    // Admin sees all courses
                }
                else if (User.IsInRole("Instructor"))
                {
                    // Faculty Isolation: Only show courses created by this faculty member on Home page
                    query = query.Where(c => c.InstructorId == currentUserId);
                }
                else
                {
                    // Student Isolation: Only show courses where this student was added by faculty
                    query = query.Where(c => c.Enrollments.Any(e => e.StudentId == currentUserId));
                }
            }
            else
            {
                // Logged-out visitors see no private course cards
                query = query.Where(c => false);
            }

            var featuredCourses = await query.Take(6).ToListAsync();
            return View(featuredCourses);
        }
    }
}