using System.Security.Claims;
using LearningManagementSystem.Data;
using LearningManagementSystem.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LearningManagementSystem.Controllers
{
    public class AccountController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly ApplicationDbContext _context;

        private const string FacultyInitialCollegePassword = "Kiot@123";

        private static readonly HashSet<string> ValidDepartments = new(StringComparer.OrdinalIgnoreCase)
        {
            "ECE", "CSE", "CIVIL", "MECHANICAL", "AI&DS", "CSBS"
        };

        public AccountController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            RoleManager<IdentityRole> roleManager,
            ApplicationDbContext context)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _roleManager = roleManager;
            _context = context;
        }

        private async Task SaveOrUpdateClaimAsync(ApplicationUser user, string claimType, string claimValue)
        {
            var claims = await _userManager.GetClaimsAsync(user);
            var existing = claims.FirstOrDefault(c => c.Type == claimType);
            if (existing != null)
            {
                await _userManager.RemoveClaimAsync(user, existing);
            }
            await _userManager.AddClaimAsync(user, new Claim(claimType, claimValue));
        }

        private static List<string> ParseAssignedStudentTokens(string? rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
                return new List<string>();

            var tokens = new List<string>();
            foreach (var line in rawText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmedLine = line.Trim();
                if (trimmedLine.StartsWith("Assigned Students:", StringComparison.OrdinalIgnoreCase))
                {
                    string afterColon = trimmedLine["Assigned Students:".Length..];
                    foreach (var part in afterColon.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        tokens.Add(part.Trim().ToLowerInvariant());
                    }
                }
            }

            return tokens.Distinct().ToList();
        }

        private static bool IsEventVisibleToStudent(CalendarEvent ev, string studentId, string studentEmailLower, HashSet<int> enrolledCourseIds)
        {
            var assignedTokens = ParseAssignedStudentTokens(ev.Description);
            if (assignedTokens.Any())
            {
                bool matchesAssigned = assignedTokens.Contains(studentId.ToLowerInvariant())
                    || (!string.IsNullOrEmpty(studentEmailLower) && assignedTokens.Contains(studentEmailLower));
                if (!matchesAssigned)
                    return false;
            }

            if (ev.CourseId.HasValue)
            {
                return enrolledCourseIds.Contains(ev.CourseId.Value);
            }

            return false;
        }

        [HttpGet]
        public IActionResult Register(string? role = null)
        {
            ViewBag.Role = role;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(string fullName, string email, string password, string? confirmPassword = null, string role = "Student", string? department = null)
        {
            ViewBag.Role = role;

            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "All fields are required.";
                return View();
            }

            if (string.IsNullOrWhiteSpace(department) || !ValidDepartments.Contains(department.Trim()))
            {
                ViewBag.Error = "Please select a department (ECE, CSE, CIVIL, MECHANICAL, AI&DS, or CSBS).";
                return View();
            }

            string assignedRole = (role == "Instructor") ? "Instructor" : "Student";

            if (assignedRole == "Instructor")
            {
                if (password != FacultyInitialCollegePassword)
                {
                    ViewBag.Error = "Faculty registration requires the college-provided initial password. You can change it after logging in.";
                    return View();
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(confirmPassword) && password != confirmPassword)
                {
                    ViewBag.Error = "Password and Confirm Password do not match.";
                    return View();
                }
            }

            var existingUser = await _userManager.FindByEmailAsync(email.Trim());
            if (existingUser != null)
            {
                ViewBag.Error = "An account with this email already exists. Please log in.";
                return View();
            }

            var user = new ApplicationUser
            {
                UserName = email.Trim(),
                Email = email.Trim(),
                FullName = fullName.Trim(),
                EmailConfirmed = true
            };

            var result = await _userManager.CreateAsync(user, password);
            if (result.Succeeded)
            {
                if (!await _roleManager.RoleExistsAsync(assignedRole))
                {
                    await _roleManager.CreateAsync(new IdentityRole(assignedRole));
                }

                await _userManager.AddToRoleAsync(user, assignedRole);
                await SaveOrUpdateClaimAsync(user, "Department", department.Trim().ToUpperInvariant());

                await _signInManager.SignInAsync(user, isPersistent: false);

                if (assignedRole == "Instructor")
                {
                    TempData["StatusMessage"] = $"Faculty account created ({department.Trim().ToUpperInvariant()}) with the college-provided initial password. You can change your password anytime below.";
                }

                return RedirectToAction("Index", "Home");
            }

            ViewBag.Error = string.Join(" ", result.Errors.Select(e => e.Description));
            return View();
        }

        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string email, string password, string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            ViewData["ReturnUrl"] = returnUrl;

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "Please enter your registered email and password.";
                ModelState.AddModelError("", "Please enter your registered email and password.");
                return View();
            }

            var user = await _userManager.FindByEmailAsync(email.Trim());
            if (user == null)
            {
                ViewBag.Error = "Invalid email or password.";
                ModelState.AddModelError("", "Invalid email or password.");
                return View();
            }

            var result = await _signInManager.PasswordSignInAsync(user.UserName!, password, isPersistent: true, lockoutOnFailure: false);
            if (result.Succeeded)
            {
                if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                    return Redirect(returnUrl);

                return RedirectToAction("Index", "Home");
            }

            ViewBag.Error = "Invalid email or password.";
            ModelState.AddModelError("", "Invalid email or password.");
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
            return RedirectToAction("Index", "Home");
        }

        [HttpGet]
        public IActionResult ForgotPassword() => View();

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(string email, string newPassword)
        {
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(newPassword))
            {
                ViewBag.Error = "Please enter both your email and a new password.";
                return View();
            }

            var user = await _userManager.FindByEmailAsync(email.Trim());
            if (user == null)
            {
                ViewBag.Error = "No account found with that email address.";
                return View();
            }

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var result = await _userManager.ResetPasswordAsync(user, token, newPassword);
            if (result.Succeeded)
            {
                ViewBag.Success = "Password updated successfully! You can now log in with your new password.";
                return View();
            }

            ViewBag.Error = string.Join(" ", result.Errors.Select(e => e.Description));
            return View();
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmNewPassword)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            if (string.IsNullOrWhiteSpace(currentPassword) || string.IsNullOrWhiteSpace(newPassword))
            {
                TempData["StatusMessage"] = "Error: Please enter both your current password and new password.";
                return RedirectToAction(nameof(Profile));
            }

            if (newPassword != confirmNewPassword)
            {
                TempData["StatusMessage"] = "Error: New Password and Confirm Password do not match.";
                return RedirectToAction(nameof(Profile));
            }

            var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
            if (result.Succeeded)
            {
                await _signInManager.RefreshSignInAsync(user);
                TempData["StatusMessage"] = "Password changed successfully! Use your new password for future logins.";
            }
            else
            {
                TempData["StatusMessage"] = "Error: " + string.Join(" ", result.Errors.Select(e => e.Description));
            }

            return RedirectToAction(nameof(Profile));
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Profile()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            var roles = await _userManager.GetRolesAsync(user);
            var claims = await _userManager.GetClaimsAsync(user);

            ViewBag.UserRole = roles.FirstOrDefault() ?? "Student";
            ViewBag.Institution = claims.FirstOrDefault(c => c.Type == "Institution")?.Value ?? "Knowledge Institute of Technology (KIOT)";
            ViewBag.Department = claims.FirstOrDefault(c => c.Type == "Department")?.Value ?? "Not Assigned";
            ViewBag.StatusMessage = TempData["StatusMessage"] as string;
            return View(user);
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Profile(string fullName, string? institution, string? department)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                user.FullName = fullName.Trim();
                await _userManager.UpdateAsync(user);
            }

            if ((User.IsInRole("Instructor") || User.IsInRole("Admin")) && !string.IsNullOrWhiteSpace(institution))
            {
                await SaveOrUpdateClaimAsync(user, "Institution", institution.Trim());
            }

            if (!string.IsNullOrWhiteSpace(department) && ValidDepartments.Contains(department.Trim()))
            {
                await SaveOrUpdateClaimAsync(user, "Department", department.Trim().ToUpperInvariant());
            }

            await _signInManager.RefreshSignInAsync(user);
            TempData["StatusMessage"] = "Profile updated successfully!";
            return RedirectToAction(nameof(Profile));
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string fullName)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            if (string.IsNullOrWhiteSpace(fullName))
            {
                TempData["StatusMessage"] = "Error: Full Name cannot be empty.";
                return RedirectToAction(nameof(Profile));
            }

            user.FullName = fullName.Trim();
            await _userManager.UpdateAsync(user);

            TempData["StatusMessage"] = "Profile updated successfully!";
            return RedirectToAction(nameof(Profile));
        }

        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Users()
        {
            var allUsers = await _userManager.Users.OrderBy(u => u.Email).ToListAsync();
            var userRolesMap = new Dictionary<string, string>();
            var userDeptMap = new Dictionary<string, string>();

            foreach (var u in allUsers)
            {
                var roles = await _userManager.GetRolesAsync(u);
                userRolesMap[u.Id] = roles.FirstOrDefault() ?? "Student";

                var claims = await _userManager.GetClaimsAsync(u);
                userDeptMap[u.Id] = claims.FirstOrDefault(c => c.Type == "Department")?.Value ?? "General / Admin";
            }

            ViewBag.UserRoles = userRolesMap;
            ViewBag.UserDepartments = userDeptMap;
            ViewBag.AdminMessage = TempData["AdminMessage"] as string;
            return View(allUsers);
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdminResetUserPassword(string userId, string newPassword)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(newPassword))
            {
                TempData["AdminMessage"] = "Error: User ID and new password are required.";
                return RedirectToAction(nameof(Users));
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                TempData["AdminMessage"] = "Error: User not found.";
                return RedirectToAction(nameof(Users));
            }

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var result = await _userManager.ResetPasswordAsync(user, token, newPassword);

            TempData["AdminMessage"] = result.Succeeded
                ? $"Password successfully updated for {user.FullName} ({user.Email})."
                : "Error: " + string.Join(" ", result.Errors.Select(e => e.Description));

            return RedirectToAction(nameof(Users));
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdminDeleteUser(string userId)
        {
            var currentAdminId = _userManager.GetUserId(User);
            if (userId == currentAdminId)
            {
                TempData["AdminMessage"] = "Error: You cannot delete your own active Admin account.";
                return RedirectToAction(nameof(Users));
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user != null)
            {
                var enrollments = _context.Enrollments.Where(e => e.StudentId == userId);
                var progresses = _context.LessonProgresses.Where(lp => lp.StudentId == userId);
                _context.LessonProgresses.RemoveRange(progresses);
                _context.Enrollments.RemoveRange(enrollments);
                await _context.SaveChangesAsync();

                await _userManager.DeleteAsync(user);
                TempData["AdminMessage"] = $"Deleted user {user.FullName} ({user.Email}).";
            }

            return RedirectToAction(nameof(Users));
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Grades()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            var enrollments = await _context.Enrollments
                .Include(e => e.Course)
                    .ThenInclude(c => c!.Lessons)
                .Where(e => e.StudentId == user.Id)
                .ToListAsync();

            var progresses = await _context.LessonProgresses
                .Where(lp => lp.StudentId == user.Id)
                .ToListAsync();

            ViewBag.Progresses = progresses;
            return View(enrollments);
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Calendar(int? year = null, int? month = null, int? courseId = null)
        {
            int targetYear = (year.HasValue && year.Value >= 2000 && year.Value <= 2100) ? year.Value : DateTime.Now.Year;
            int targetMonth = month ?? DateTime.Now.Month;

            if (targetMonth < 1) { targetMonth = 12; targetYear--; }
            if (targetMonth > 12) { targetMonth = 1; targetYear++; }
            if (targetYear < 2000) targetYear = DateTime.Now.Year;

            var currentUser = await _userManager.GetUserAsync(User);
            var userId = currentUser?.Id ?? _userManager.GetUserId(User) ?? "";
            string studentEmailLower = (currentUser?.Email ?? User.Identity?.Name ?? "").Trim().ToLowerInvariant();

            bool isAdmin = User.IsInRole("Admin");
            bool isInstructorOnly = User.IsInRole("Instructor") && !isAdmin;
            bool isStudentOnly = !isAdmin && !User.IsInRole("Instructor");

            var enrolledCourseIds = new HashSet<int>();
            if (!string.IsNullOrEmpty(userId))
            {
                enrolledCourseIds = (await _context.Enrollments
                    .Where(e => e.StudentId == userId)
                    .Select(e => e.CourseId)
                    .Distinct()
                    .ToListAsync()).ToHashSet();
            }

            var coursesQuery = _context.Courses
                .Include(c => c.Lessons)
                .AsQueryable();

            if (isInstructorOnly)
            {
                coursesQuery = coursesQuery.Where(c => c.InstructorId == userId);
            }
            else if (isStudentOnly)
            {
                coursesQuery = coursesQuery.Where(c => enrolledCourseIds.Contains(c.Id));
            }

            var courses = await coursesQuery.OrderBy(c => c.Title).ToListAsync();

            var query = _context.CalendarEvents
                .Include(e => e.Course)
                .Include(e => e.Lesson)
                .Where(e => e.EventDate.Year == targetYear && e.EventDate.Month == targetMonth);

            if (isInstructorOnly)
            {
                var ownedCourseIds = courses.Select(c => c.Id).ToList();
                query = query.Where(e => e.CourseId != null && ownedCourseIds.Contains(e.CourseId.Value));
            }

            if (courseId.HasValue && courseId.Value > 0)
            {
                if (isStudentOnly && !enrolledCourseIds.Contains(courseId.Value))
                {
                    courseId = null;
                }
                else
                {
                    query = query.Where(e => e.CourseId == courseId.Value);
                }
            }

            var rawEvents = await query.OrderBy(e => e.EventDate).ToListAsync();

            var events = isStudentOnly
                ? rawEvents.Where(e => IsEventVisibleToStudent(e, userId, studentEmailLower, enrolledCourseIds)).ToList()
                : rawEvents;

            ViewBag.Courses = courses;
            ViewBag.TargetYear = targetYear;
            ViewBag.TargetMonth = targetMonth;
            ViewBag.SelectedCourseId = courseId;
            ViewBag.CalendarMessage = TempData["CalendarMessage"] as string;
            return View(events);
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> QuizOverview(int id)
        {
            var ev = await _context.CalendarEvents
                .Include(e => e.Course)
                    .ThenInclude(c => c!.Lessons)
                .Include(e => e.Lesson)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (ev == null)
                return RedirectToAction(nameof(Calendar));

            if (!User.IsInRole("Admin") && !User.IsInRole("Instructor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                var userId = currentUser?.Id ?? _userManager.GetUserId(User) ?? "";
                string studentEmailLower = (currentUser?.Email ?? User.Identity?.Name ?? "").Trim().ToLowerInvariant();
                var enrolledCourseIds = (await _context.Enrollments
                    .Where(e => e.StudentId == userId)
                    .Select(e => e.CourseId)
                    .Distinct()
                    .ToListAsync()).ToHashSet();

                if (!IsEventVisibleToStudent(ev, userId, studentEmailLower, enrolledCourseIds))
                    return RedirectToAction(nameof(Calendar));
            }

            Lesson? previousLesson = null;
            if (ev.Course != null && ev.Course.Lessons.Any())
            {
                var orderedLessons = ev.Course.Lessons.OrderBy(l => l.Id).ToList();
                if (ev.LessonId.HasValue)
                {
                    int idx = orderedLessons.FindIndex(l => l.Id == ev.LessonId.Value);
                    if (idx > 0) previousLesson = orderedLessons[idx - 1];
                }
                else if (orderedLessons.Count > 1)
                {
                    previousLesson = orderedLessons[0];
                }
            }

            ViewBag.PreviousLesson = previousLesson;
            return View(ev);
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateCalendarEvent(
            string title,
            int? courseId,
            int? lessonId,
            DateTime? openDateTime,
            DateTime? closeDateTime,
            int timeLimitMinutes = 30,
            int passPercentage = 50,
            string? description = null,
            string? assignedStudents = null)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                TempData["CalendarMessage"] = "Error: Assessment / Event title is required.";
                return RedirectToAction(nameof(Calendar));
            }

            var user = await _userManager.GetUserAsync(User);
            int? validCourseId = (courseId.HasValue && courseId.Value > 0) ? courseId.Value : null;

            if (validCourseId.HasValue && User.IsInRole("Instructor") && !User.IsInRole("Admin"))
            {
                var ownsCourse = await _context.Courses.AnyAsync(c => c.Id == validCourseId.Value && c.InstructorId == user!.Id);
                if (!ownsCourse)
                {
                    TempData["CalendarMessage"] = "Error: You can only schedule events for your own courses.";
                    return RedirectToAction(nameof(Calendar));
                }
            }

            DateTime validOpen = (openDateTime.HasValue && openDateTime.Value.Year >= 2000)
                ? openDateTime.Value
                : DateTime.Now;

            DateTime? validClose = (closeDateTime.HasValue && closeDateTime.Value.Year >= 2000)
                ? closeDateTime.Value
                : null;

            if (validOpen.Date < DateTime.Now.Date)
            {
                TempData["CalendarMessage"] = "Error: Cannot allocate an assessment on a past date. Please select today or a future date.";
                return RedirectToAction(nameof(Calendar), new { courseId });
            }

            if (validClose.HasValue)
            {
                if (validClose.Value.Date < DateTime.Now.Date)
                {
                    TempData["CalendarMessage"] = "Error: Deadline / Closing date cannot be in the past.";
                    return RedirectToAction(nameof(Calendar), new { year = validOpen.Year, month = validOpen.Month, courseId });
                }

                if (validClose.Value <= validOpen)
                {
                    TempData["CalendarMessage"] = "Error: Closing deadline must be after the Opened date & time.";
                    return RedirectToAction(nameof(Calendar), new { year = validOpen.Year, month = validOpen.Month, courseId });
                }
            }

            string finalDescription = description?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(assignedStudents))
            {
                string cleanAssigned = string.Join(", ",
                    assignedStudents.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Trim())
                        .Where(s => !string.IsNullOrEmpty(s))
                        .Distinct());

                if (!string.IsNullOrEmpty(cleanAssigned))
                {
                    finalDescription = string.IsNullOrEmpty(finalDescription)
                        ? $"Assigned Students: {cleanAssigned}"
                        : $"{finalDescription}\nAssigned Students: {cleanAssigned}";
                }
            }

            string creator = user?.FullName ?? User.Identity?.Name ?? "Faculty";
            string cleanTitle = title.Trim();
            int? validLessonId = (lessonId.HasValue && lessonId.Value > 0) ? lessonId.Value : null;

            _context.CalendarEvents.Add(new CalendarEvent
            {
                Title = validClose.HasValue ? $"{cleanTitle} opens" : cleanTitle,
                EventType = validClose.HasValue ? "Opens" : "Assessment",
                Description = string.IsNullOrWhiteSpace(finalDescription) ? null : finalDescription,
                EventDate = validOpen,
                OpenDateTime = validOpen,
                CloseDateTime = validClose,
                TimeLimitMinutes = timeLimitMinutes > 0 ? timeLimitMinutes : 30,
                PassPercentage = passPercentage > 0 ? passPercentage : 50,
                CourseId = validCourseId,
                LessonId = validLessonId,
                CreatedByName = creator
            });

            if (validClose.HasValue)
            {
                _context.CalendarEvents.Add(new CalendarEvent
                {
                    Title = $"{cleanTitle} closes",
                    EventType = "Closes",
                    Description = string.IsNullOrWhiteSpace(finalDescription) ? null : finalDescription,
                    EventDate = validClose.Value,
                    OpenDateTime = validOpen,
                    CloseDateTime = validClose,
                    TimeLimitMinutes = timeLimitMinutes > 0 ? timeLimitMinutes : 30,
                    PassPercentage = passPercentage > 0 ? passPercentage : 50,
                    CourseId = validCourseId,
                    LessonId = validLessonId,
                    CreatedByName = creator
                });
            }

            await _context.SaveChangesAsync();
            TempData["CalendarMessage"] = validClose.HasValue
                ? $"Scheduled '{cleanTitle}' (Opens {validOpen:dd MMM, hh:mm tt} & Closes {validClose.Value:dd MMM, hh:mm tt})!"
                : $"Scheduled '{cleanTitle}' on {validOpen:dd MMM yyyy, hh:mm tt}!";

            return RedirectToAction(nameof(Calendar), new { year = validOpen.Year, month = validOpen.Month, courseId = validCourseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCalendarEvent(int id, int year, int month, int? courseId)
        {
            var ev = await _context.CalendarEvents.Include(e => e.Course).FirstOrDefaultAsync(e => e.Id == id);
            if (ev != null)
            {
                var userId = _userManager.GetUserId(User);
                if (ev.Course != null && User.IsInRole("Instructor") && !User.IsInRole("Admin") && ev.Course.InstructorId != userId)
                {
                    TempData["CalendarMessage"] = "Error: You cannot delete events from another faculty's course.";
                    return RedirectToAction(nameof(Calendar), new { year = (year >= 2000 ? year : DateTime.Now.Year), month, courseId });
                }

                _context.CalendarEvents.Remove(ev);
                await _context.SaveChangesAsync();
                TempData["CalendarMessage"] = "Calendar event removed.";
            }
            return RedirectToAction(nameof(Calendar), new { year = (year >= 2000 ? year : DateTime.Now.Year), month, courseId });
        }

        [HttpGet]
        [Authorize]
        public IActionResult PrivateFiles()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "general";
            var folderPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "private", userId);
            Directory.CreateDirectory(folderPath);

            var files = Directory.GetFiles(folderPath)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();

            ViewBag.UserId = userId;
            return View(files);
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadPrivateFile(IFormFile file)
        {
            if (file != null && file.Length > 0)
            {
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "general";
                var folderPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "private", userId);
                Directory.CreateDirectory(folderPath);

                var safeName = Path.GetFileName(file.FileName);
                var filePath = Path.Combine(folderPath, safeName);

                using var stream = new FileStream(filePath, FileMode.Create);
                await file.CopyToAsync(stream);
                TempData["FileMessage"] = "File uploaded to your Private Files.";
            }
            return RedirectToAction(nameof(PrivateFiles));
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public IActionResult DeletePrivateFile(string fileName)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "general";
            var safeName = Path.GetFileName(fileName);
            var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "private", userId, safeName);

            if (System.IO.File.Exists(filePath))
            {
                System.IO.File.Delete(filePath);
                TempData["FileMessage"] = "File deleted.";
            }
            return RedirectToAction(nameof(PrivateFiles));
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Reports()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");

            var enrollments = await _context.Enrollments
                .Include(e => e.Course)
                    .ThenInclude(c => c!.Lessons)
                .Where(e => e.StudentId == user.Id)
                .ToListAsync();

            var progresses = await _context.LessonProgresses
                .Where(lp => lp.StudentId == user.Id)
                .ToListAsync();

            ViewBag.Progresses = progresses;
            return View(enrollments);
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Preferences()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login");
            return View(user);
        }
    }
}