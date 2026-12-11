using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LearningManagementSystem.Data;
using LearningManagementSystem.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LearningManagementSystem.Controllers
{
    public class SubjectsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IWebHostEnvironment _env;

        public SubjectsController(ApplicationDbContext context, UserManager<ApplicationUser> userManager, IWebHostEnvironment env)
        {
            _context = context;
            _userManager = userManager;
            _env = env;
        }

        private bool CanManageCourse(Course course)
        {
            if (User.IsInRole("Admin")) return true;
            if (User.IsInRole("Instructor"))
            {
                var currentUserId = _userManager.GetUserId(User);
                return !string.IsNullOrEmpty(currentUserId) && course.InstructorId == currentUserId;
            }
            return false;
        }

        private static string NormalizeDepartment(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "General";
            string val = raw.Trim().ToUpperInvariant();
            if (val.Contains("ECE") || val.Contains("ELECTRONICS")) return "ECE";
            if (val.Contains("CSBS") || val.Contains("BUSINESS")) return "CSBS";
            if (val.Contains("CSE") || val.Contains("COMPUTER SCIENCE")) return "CSE";
            if (val.Contains("CIVIL")) return "CIVIL";
            if (val.Contains("MECH")) return "MECHANICAL";
            if (val.Contains("AI&DS") || val.Contains("AIDS") || val.Contains("ARTIFICIAL")) return "AI&DS";
            if (val.Contains("OPEN")) return "OPEN ELECTIVE";
            return val;
        }

        private static string DetectStudentDepartment(ApplicationUser user, string? claimDept)
        {
            if (!string.IsNullOrWhiteSpace(claimDept))
                return NormalizeDepartment(claimDept);
            string emailLower = (user.Email ?? "").ToLowerInvariant();
            if (emailLower.Contains("ece")) return "ECE";
            if (emailLower.Contains("csbs")) return "CSBS";
            if (emailLower.Contains("cse")) return "CSE";
            if (emailLower.Contains("civil")) return "CIVIL";
            if (emailLower.Contains("mech")) return "MECHANICAL";
            if (emailLower.Contains("aids") || emailLower.Contains("ai&ds")) return "AI&DS";
            return "General";
        }

        private static string GetCourseReportTableName(Course course)
        {
            string cleanTitle = Regex.Replace(course.Title ?? "Course", @"[^a-zA-Z0-9]+", "_").Trim('_');
            if (cleanTitle.Length > 45) cleanTitle = cleanTitle[..45];
            return $"CourseReport_{course.Id}_{cleanTitle}";
        }

        private async Task SyncDedicatedCourseReportTableAsync(int courseId)
        {
            var course = await _context.Courses
                .Include(c => c.Lessons)
                .Include(c => c.Enrollments)
                    .ThenInclude(e => e.Student)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return;

            string tableName = GetCourseReportTableName(course);
            var lessonIds = course.Lessons.Select(l => l.Id).ToList();
            var progresses = await _context.LessonProgresses
                .Where(lp => lessonIds.Contains(lp.LessonId))
                .ToListAsync();

            int totalModules = course.Lessons.Count;
            int totalMaxMarks = course.Lessons.Where(l => l.HasAssessment).Sum(l => l.MaxMarks);

            string dropSql = $@"
                IF OBJECT_ID('dbo.[{tableName}]', 'U') IS NOT NULL
                    DROP TABLE dbo.[{tableName}];";
            await _context.Database.ExecuteSqlRawAsync(dropSql);

            string createSql = $@"
                CREATE TABLE dbo.[{tableName}] (
                    ReportRowId INT IDENTITY(1,1) PRIMARY KEY,
                    CourseId INT NOT NULL,
                    CourseName NVARCHAR(250) NOT NULL,
                    StudentName NVARCHAR(200) NOT NULL,
                    StudentEmail NVARCHAR(200) NOT NULL,
                    CompletedModules INT NOT NULL,
                    TotalModules INT NOT NULL,
                    CompletionPercentage INT NOT NULL,
                    AssessmentMarksObtained INT NOT NULL,
                    TotalAssessmentMaxMarks INT NOT NULL,
                    CertificateCode NVARCHAR(100) NOT NULL,
                    LastUpdatedUtc DATETIME2 NOT NULL
                );";
            await _context.Database.ExecuteSqlRawAsync(createSql);

            var uniqueEnrollments = course.Enrollments
                .Where(e => e.Student != null)
                .GroupBy(e => e.StudentId)
                .Select(g => g.First())
                .OrderBy(e => e.Student!.FullName);

            foreach (var enrollment in uniqueEnrollments)
            {
                var student = enrollment.Student!;
                var studentProgs = progresses.Where(p => p.StudentId == student.Id).ToList();
                int completedCount = studentProgs.Count;
                int pct = totalModules > 0 ? (int)((double)completedCount / totalModules * 100) : 0;
                int obtainedMarks = studentProgs.Where(p => p.AssessmentScore.HasValue).Sum(p => p.AssessmentScore!.Value);
                string certCode = (course.IsCourseCompleted && !string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                    ? enrollment.CertificateCode
                    : (course.IsCourseCompleted ? "Eligible" : "Course In Progress");

                string insertSql = $@"
                    INSERT INTO dbo.[{tableName}]
                    (CourseId, CourseName, StudentName, StudentEmail, CompletedModules, TotalModules, CompletionPercentage, AssessmentMarksObtained, TotalAssessmentMaxMarks, CertificateCode, LastUpdatedUtc)
                    VALUES ({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}});";

                await _context.Database.ExecuteSqlRawAsync(
                    insertSql,
                    course.Id,
                    course.Title,
                    student.FullName,
                    student.Email ?? "",
                    completedCount,
                    totalModules,
                    pct,
                    obtainedMarks,
                    totalMaxMarks,
                    certCode,
                    DateTime.UtcNow);
            }
        }

        private static string EscapePdfText(string? input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            var asciiSafe = new StringBuilder(input.Length);
            foreach (char ch in input)
            {
                if (ch >= 32 && ch <= 126)
                {
                    asciiSafe.Append(ch);
                }
                else if (ch == '\u2013' || ch == '\u2014')
                {
                    asciiSafe.Append('-');
                }
                else
                {
                    asciiSafe.Append(' ');
                }
            }

            return asciiSafe.ToString()
                .Replace("\\", "\\\\")
                .Replace("(", "\\(")
                .Replace(")", "\\)");
        }

        private static List<string> WrapCellText(string text, int maxCharsPerLine)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                result.Add(string.Empty);
                return result;
            }

            maxCharsPerLine = Math.Max(4, maxCharsPerLine);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var currentLine = new StringBuilder();

            foreach (var rawWord in words)
            {
                string word = rawWord;
                while (word.Length > maxCharsPerLine)
                {
                    if (currentLine.Length > 0)
                    {
                        result.Add(currentLine.ToString());
                        currentLine.Clear();
                    }
                    result.Add(word.Substring(0, maxCharsPerLine));
                    word = word.Substring(maxCharsPerLine);
                }

                if (currentLine.Length == 0)
                {
                    currentLine.Append(word);
                }
                else if (currentLine.Length + 1 + word.Length <= maxCharsPerLine)
                {
                    currentLine.Append(' ').Append(word);
                }
                else
                {
                    result.Add(currentLine.ToString());
                    currentLine.Clear();
                    currentLine.Append(word);
                }
            }

            if (currentLine.Length > 0)
            {
                result.Add(currentLine.ToString());
            }

            return result.Count > 0 ? result : new List<string> { string.Empty };
        }

        private static byte[] BuildTabularReportPdf(
            string courseTitle,
            string subtitle,
            List<string> headers,
            List<List<string>> rows)
        {
            const double pageWidth = 792.0;
            const double pageHeight = 612.0;
            const double marginX = 24.0;
            const double tableWidth = pageWidth - (marginX * 2.0);
            const double topStartY = pageHeight - 36.0;
            const double bottomLimitY = 36.0;
            const double fontSize = 7.5;
            const double lineHeight = 9.5;
            const double cellPadX = 3.5;
            const double cellPadY = 4.0;

            int colCount = Math.Max(1, headers.Count);
            double[] colWidths = new double[colCount];
            int[] colCharCaps = new int[colCount];

            double[] weights = new double[colCount];
            for (int c = 0; c < colCount; c++)
            {
                string h = headers[c].ToLowerInvariant();
                if (h.Contains("student")) weights[c] = 1.65;
                else if (h.Contains("email")) weights[c] = 1.65;
                else if (h.Contains("course")) weights[c] = 1.15;
                else if (h.Contains("status")) weights[c] = 0.95;
                else if (h.Contains("dept")) weights[c] = 0.75;
                else if (h.Contains("completed") || h.Contains("total") || h.Contains("%") || h.Contains("completion")) weights[c] = 0.85;
                else if (h.StartsWith("a") && h.Contains(":")) weights[c] = 1.15;
                else if (h.Contains("obtained") || h.Contains("max")) weights[c] = 0.85;
                else if (h.Contains("certificate")) weights[c] = 1.35;
                else weights[c] = 1.0;
            }

            double weightSum = weights.Sum();
            for (int c = 0; c < colCount; c++)
            {
                colWidths[c] = tableWidth * (weights[c] / weightSum);
                double usableW = Math.Max(16.0, colWidths[c] - (cellPadX * 2.0));
                colCharCaps[c] = Math.Max(4, (int)Math.Floor(usableW / 5.2));
            }

            double MeasureRowHeight(IList<string> cells)
            {
                int maxLines = 1;
                for (int c = 0; c < colCount; c++)
                {
                    string val = c < cells.Count ? (cells[c] ?? string.Empty) : string.Empty;
                    int wrappedCount = WrapCellText(val, colCharCaps[c]).Count;
                    if (wrappedCount > maxLines) maxLines = wrappedCount;
                }
                return (maxLines * lineHeight) + (cellPadY * 2.0);
            }

            double headerHeight = MeasureRowHeight(headers);

            var allRowSpecs = new List<(IList<string> Cells, double Height, bool IsHeader)>();
            allRowSpecs.Add((headers, headerHeight, true));
            foreach (var r in rows)
            {
                allRowSpecs.Add((r, MeasureRowHeight(r), false));
            }

            var pageRowGroups = new List<List<(IList<string> Cells, double Height, bool IsHeader)>>();
            var currentGroup = new List<(IList<string> Cells, double Height, bool IsHeader)>();
            double availTop = topStartY - 30.0;
            double usedH = 0.0;

            for (int i = 0; i < allRowSpecs.Count; i++)
            {
                var item = allRowSpecs[i];
                if (i == 0)
                {
                    currentGroup.Add(item);
                    usedH += item.Height;
                    continue;
                }

                if (availTop - usedH - item.Height < bottomLimitY && currentGroup.Count > 1)
                {
                    pageRowGroups.Add(currentGroup);
                    currentGroup = new List<(IList<string> Cells, double Height, bool IsHeader)>
                    {
                        allRowSpecs[0],
                        item
                    };
                    usedH = allRowSpecs[0].Height + item.Height;
                }
                else
                {
                    currentGroup.Add(item);
                    usedH += item.Height;
                }
            }
            if (currentGroup.Any())
            {
                pageRowGroups.Add(currentGroup);
            }

            var pagesStreams = new List<string>();
            var inv = CultureInfo.InvariantCulture;

            foreach (var grp in pageRowGroups)
            {
                var pSb = new StringBuilder();
                double y = topStartY;

                pSb.AppendLine("BT");
                pSb.AppendLine("/F2 14 Tf");
                pSb.AppendLine(string.Format(inv, "1 0 0 1 {0:F2} {1:F2} Tm", marginX, y));
                pSb.AppendLine($"({EscapePdfText(courseTitle)}) Tj");
                pSb.AppendLine("ET");

                y -= 15.0;
                pSb.AppendLine("BT");
                pSb.AppendLine("/F1 8.5 Tf");
                pSb.AppendLine(string.Format(inv, "1 0 0 1 {0:F2} {1:F2} Tm", marginX, y));
                pSb.AppendLine($"({EscapePdfText(subtitle)}) Tj");
                pSb.AppendLine("ET");

                y -= 12.0;

                foreach (var entry in grp)
                {
                    double rTop = y;
                    double rBot = y - entry.Height;

                    if (entry.IsHeader)
                    {
                        pSb.AppendLine("0.85 0.89 0.94 rg");
                        pSb.AppendLine(string.Format(inv, "{0:F2} {1:F2} {2:F2} {3:F2} re f", marginX, rBot, tableWidth, entry.Height));
                        pSb.AppendLine("0 0 0 rg");
                    }

                    pSb.AppendLine("0.55 0.60 0.65 RG");
                    pSb.AppendLine("0.6 w");
                    pSb.AppendLine(string.Format(inv, "{0:F2} {1:F2} {2:F2} {3:F2} re S", marginX, rBot, tableWidth, entry.Height));

                    double xPos = marginX;
                    for (int c = 0; c < colCount; c++)
                    {
                        if (c > 0)
                        {
                            pSb.AppendLine(string.Format(inv, "{0:F2} {1:F2} m {0:F2} {2:F2} l S", xPos, rBot, rTop));
                        }

                        string txt = c < entry.Cells.Count ? (entry.Cells[c] ?? string.Empty) : string.Empty;
                        var linesWrapped = WrapCellText(txt, colCharCaps[c]);
                        double lineY = rTop - cellPadY - (fontSize * 0.85);

                        pSb.AppendLine("BT");
                        pSb.AppendLine(entry.IsHeader ? "/F2 7.5 Tf" : "/F1 7.5 Tf");
                        foreach (var lStr in linesWrapped)
                        {
                            pSb.AppendLine(string.Format(inv, "1 0 0 1 {0:F2} {1:F2} Tm", xPos + cellPadX, lineY));
                            pSb.AppendLine($"({EscapePdfText(lStr)}) Tj");
                            lineY -= lineHeight;
                        }
                        pSb.AppendLine("ET");

                        xPos += colWidths[c];
                    }

                    y = rBot;
                }

                pagesStreams.Add(pSb.ToString());
            }

            int totalObjects = 4 + pagesStreams.Count * 2;
            var objects = new Dictionary<int, byte[]>();
            var pageObjectIds = new List<int>();

            for (int p = 0; p < pagesStreams.Count; p++)
            {
                int pageObjId = 5 + p * 2;
                int contentObjId = pageObjId + 1;
                pageObjectIds.Add(pageObjId);

                byte[] contentBytes = Encoding.ASCII.GetBytes(pagesStreams[p]);
                string contentObj =
                    $"{contentObjId} 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n{Encoding.ASCII.GetString(contentBytes)}endstream\nendobj\n";
                objects[contentObjId] = Encoding.ASCII.GetBytes(contentObj);

                string pageObj =
                    $"{pageObjId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 792 612] " +
                    $"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObjId} 0 R >>\nendobj\n";
                objects[pageObjId] = Encoding.ASCII.GetBytes(pageObj);
            }

            string kidsStr = string.Join(" ", pageObjectIds.Select(id => $"{id} 0 R"));
            objects[1] = Encoding.ASCII.GetBytes("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            objects[2] = Encoding.ASCII.GetBytes($"2 0 obj\n<< /Type /Pages /Kids [{kidsStr}] /Count {pagesStreams.Count} >>\nendobj\n");
            objects[3] = Encoding.ASCII.GetBytes("3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
            objects[4] = Encoding.ASCII.GetBytes("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n");

            using var ms = new MemoryStream();
            byte[] headerBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n");
            ms.Write(headerBytes, 0, headerBytes.Length);

            var offsets = new long[totalObjects + 1];
            for (int objId = 1; objId <= totalObjects; objId++)
            {
                offsets[objId] = ms.Position;
                byte[] objBytes = objects[objId];
                ms.Write(objBytes, 0, objBytes.Length);
            }

            long xrefStart = ms.Position;
            var xref = new StringBuilder();
            xref.AppendLine($"xref\n0 {totalObjects + 1}");
            xref.AppendLine("0000000000 65535 f ");
            for (int objId = 1; objId <= totalObjects; objId++)
            {
                xref.AppendLine(offsets[objId].ToString("D10", inv) + " 00000 n ");
            }
            xref.AppendLine("trailer");
            xref.AppendLine($"<< /Size {totalObjects + 1} /Root 1 0 R >>");
            xref.AppendLine("startxref");
            xref.AppendLine(xrefStart.ToString(inv));
            xref.Append("%%EOF");

            byte[] xrefBytes = Encoding.ASCII.GetBytes(xref.ToString());
            ms.Write(xrefBytes, 0, xrefBytes.Length);
            return ms.ToArray();
        }

        [Authorize]
        public async Task<IActionResult> Index()
        {
            var currentUserId = _userManager.GetUserId(User);
            var query = _context.Courses
                .Include(c => c.Instructor)
                .Include(c => c.Lessons)
                .Include(c => c.Enrollments)
                .AsQueryable();

            if (User.IsInRole("Admin"))
            {
            }
            else if (User.IsInRole("Instructor"))
            {
                query = query.Where(c => c.InstructorId == currentUserId);
            }
            else
            {
                query = query.Where(c => c.Enrollments.Any(e => e.StudentId == currentUserId));
            }

            var courses = await query.ToListAsync();
            ViewBag.AccessError = TempData["CourseAccessError"] as string;
            return View(courses);
        }

        [Authorize]
        public async Task<IActionResult> Details(int id)
        {
            var course = await _context.Courses
                .Include(c => c.Instructor)
                .Include(c => c.Lessons.OrderBy(l => l.OrderIndex))
                    .ThenInclude(l => l.Questions)
                .Include(c => c.Enrollments)
                    .ThenInclude(e => e.Student)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (course == null) return NotFound();

            var userId = _userManager.GetUserId(User);
            if (User.IsInRole("Instructor") && !User.IsInRole("Admin") && !CanManageCourse(course))
            {
                TempData["CourseAccessError"] = "Access Denied: You can only view and manage courses created by you.";
                return RedirectToAction(nameof(Index));
            }

            var enrollment = userId != null
                ? course.Enrollments.FirstOrDefault(e => e.StudentId == userId)
                : null;
            if (!User.IsInRole("Instructor") && !User.IsInRole("Admin") && enrollment == null)
            {
                TempData["CourseAccessError"] = "Access Restricted: Only students added by the course faculty can access this course.";
                return RedirectToAction(nameof(Index));
            }

            var lessonIds = course.Lessons.Select(l => l.Id).ToList();
            var completedLessonIds = userId != null
                ? await _context.LessonProgresses
                    .Where(lp => lp.StudentId == userId && lessonIds.Contains(lp.LessonId))
                    .Select(lp => lp.LessonId)
                    .ToListAsync()
                : new List<int>();

            var allStudents = (await _userManager.GetUsersInRoleAsync("Student")).DistinctBy(s => s.Id).ToList();
            var studentDepartments = new Dictionary<string, string>();
            var allStudentsDirectory = new List<(string Id, string FullName, string Email, string Department)>();

            foreach (var st in allStudents.OrderBy(s => s.Email))
            {
                var claims = await _userManager.GetClaimsAsync(st);
                var claimDept = claims.FirstOrDefault(c => c.Type == "Department")?.Value;
                string dept = DetectStudentDepartment(st, claimDept);
                studentDepartments[st.Id] = dept;
                allStudentsDirectory.Add((st.Id, st.FullName, st.Email ?? "", dept));
            }

            ViewBag.Enrollment = enrollment;
            ViewBag.CompletedLessonIds = completedLessonIds;
            ViewBag.ReportTableName = GetCourseReportTableName(course);
            ViewBag.StudentDepartments = studentDepartments;
            ViewBag.AllStudentsDirectory = allStudentsDirectory;
            ViewBag.EnrollMessage = TempData["EnrollMessage"] as string;
            return View(course);
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetCourseCompleted(int courseId, string? isCompleted = null)
        {
            var course = await _context.Courses
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            bool targetCompleted;
            if (!string.IsNullOrWhiteSpace(isCompleted))
            {
                var token = isCompleted.Split(',').LastOrDefault()?.Trim().ToLowerInvariant();
                targetCompleted = token == "true" || token == "on" || token == "1";
            }
            else
            {
                targetCompleted = !course.IsCourseCompleted;
            }

            course.IsCourseCompleted = targetCompleted;
            if (targetCompleted)
            {
                foreach (var enrollment in course.Enrollments)
                {
                    if (string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                    {
                        string prefix = enrollment.StudentId.Length >= 6
                            ? enrollment.StudentId[..6].ToUpperInvariant()
                            : enrollment.StudentId.ToUpperInvariant();
                        enrollment.CertificateCode = $"KIOT-{course.Id}-{prefix}";
                    }
                }
            }

            await _context.SaveChangesAsync();
            await SyncDedicatedCourseReportTableAsync(courseId);
            TempData["EnrollMessage"] = targetCompleted
                ? $"Course '{course.Title}' is now marked as COMPLETED. Certificates are ready and CSV/PDF reports are available."
                : $"Course '{course.Title}' is marked as NOT COMPLETED. Certificates are locked until course completion is enabled.";
            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [Authorize]
        public async Task<IActionResult> TakeQuiz(int courseId, int lessonId)
        {
            var course = await _context.Courses
                .Include(c => c.Lessons.OrderBy(l => l.OrderIndex))
                    .ThenInclude(l => l.Questions)
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();

            var userId = _userManager.GetUserId(User);
            if (User.IsInRole("Instructor") && !User.IsInRole("Admin") && !CanManageCourse(course))
                return RedirectToAction(nameof(Index));

            var enrollment = userId != null
                ? course.Enrollments.FirstOrDefault(e => e.StudentId == userId)
                : null;
            if (!User.IsInRole("Instructor") && !User.IsInRole("Admin") && enrollment == null)
                return RedirectToAction(nameof(Index));

            var lesson = course.Lessons.FirstOrDefault(l => l.Id == lessonId && l.HasAssessment)
                ?? course.Lessons.FirstOrDefault(l => l.HasAssessment);
            if (lesson == null)
                return RedirectToAction(nameof(Details), new { id = courseId });

            var existingProgress = userId != null
                ? await _context.LessonProgresses.FirstOrDefaultAsync(lp => lp.StudentId == userId && lp.LessonId == lesson.Id)
                : null;

            ViewBag.ActiveLesson = lesson;
            ViewBag.ExistingScore = existingProgress?.AssessmentScore;
            return View(course);
        }

        [Authorize]
        public async Task<IActionResult> Learn(int id, int? lessonId = null)
        {
            var course = await _context.Courses
                .Include(c => c.Instructor)
                .Include(c => c.Lessons.OrderBy(l => l.OrderIndex))
                    .ThenInclude(l => l.Questions)
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (course == null || !course.Lessons.Any())
            {
                TempData["CourseAccessError"] = "Course or lessons not found.";
                return RedirectToAction(nameof(Index));
            }

            var userId = _userManager.GetUserId(User);
            if (User.IsInRole("Instructor") && !User.IsInRole("Admin") && !CanManageCourse(course))
            {
                TempData["CourseAccessError"] = "Access Denied: You can only view courses created by you.";
                return RedirectToAction(nameof(Index));
            }

            var enrollment = userId != null
                ? course.Enrollments.FirstOrDefault(e => e.StudentId == userId)
                : null;
            if (!User.IsInRole("Instructor") && !User.IsInRole("Admin") && enrollment == null)
            {
                TempData["CourseAccessError"] = "Access Restricted: Only students added by the course faculty can access this course.";
                return RedirectToAction(nameof(Index));
            }

            var activeLesson = (lessonId.HasValue
                ? course.Lessons.FirstOrDefault(l => l.Id == lessonId.Value)
                : null) ?? course.Lessons.First();

            var allLessonIds = course.Lessons.Select(l => l.Id).ToList();
            var progresses = userId != null
                ? await _context.LessonProgresses
                    .Where(lp => lp.StudentId == userId && allLessonIds.Contains(lp.LessonId))
                    .ToListAsync()
                : new List<LessonProgress>();

            var completedLessonIds = progresses.Select(p => p.LessonId).Distinct().ToList();
            int totalLessons = course.Lessons.Count;
            int progressPercent = totalLessons > 0
                ? (int)Math.Round((double)completedLessonIds.Count / totalLessons * 100)
                : 0;
            bool allModulesCompleted = totalLessons > 0 && completedLessonIds.Count >= totalLessons;
            bool canClaimCertificate = course.IsCourseCompleted && allModulesCompleted;
            var activeProgress = progresses.FirstOrDefault(p => p.LessonId == activeLesson.Id);

            ViewBag.ActiveLesson = activeLesson;
            ViewBag.CompletedLessonIds = completedLessonIds;
            ViewBag.ProgressPercent = progressPercent;
            ViewBag.ActiveScore = activeProgress?.AssessmentScore;
            ViewBag.CanClaimCertificate = canClaimCertificate;
            ViewBag.IsCourseCompleted = course.IsCourseCompleted;
            return View(course);
        }

        [HttpPost]
        [Authorize]
        public async Task<IActionResult> MarkLessonComplete(int lessonId, int courseId, Dictionary<int, string>? answers)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId))
                return Json(new { success = false, message = "Please sign in again." });

            var course = await _context.Courses
                .Include(c => c.Lessons)
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            var lesson = await _context.Lessons
                .Include(l => l.Questions)
                .FirstOrDefaultAsync(l => l.Id == lessonId && l.CourseId == courseId);
            if (course == null || lesson == null)
                return Json(new { success = false, message = "Course or lesson not found." });

            int? computedScore = null;
            if (lesson.HasAssessment && lesson.Questions.Any())
            {
                int score = 0;
                foreach (var q in lesson.Questions)
                {
                    if (answers != null && answers.TryGetValue(q.Id, out var selected) &&
                        string.Equals(selected?.Trim(), q.CorrectOption?.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        score += q.Marks;
                    }
                }
                computedScore = score;
            }

            var existing = await _context.LessonProgresses
                .FirstOrDefaultAsync(lp => lp.StudentId == userId && lp.LessonId == lessonId);
            if (existing == null)
            {
                _context.LessonProgresses.Add(new LessonProgress
                {
                    StudentId = userId,
                    LessonId = lessonId,
                    AssessmentScore = computedScore
                });
            }
            else if (computedScore.HasValue)
            {
                existing.AssessmentScore = computedScore;
            }

            await _context.SaveChangesAsync();

            var allLessonIds = course.Lessons.Select(l => l.Id).ToList();
            var completedCount = await _context.LessonProgresses
                .Where(lp => lp.StudentId == userId && allLessonIds.Contains(lp.LessonId))
                .Select(lp => lp.LessonId)
                .Distinct()
                .CountAsync();

            int totalLessons = course.Lessons.Count;
            int progressPercent = totalLessons > 0
                ? (int)Math.Round((double)completedCount / totalLessons * 100)
                : 0;
            bool allModulesCompleted = totalLessons > 0 && completedCount >= totalLessons;
            bool certificateUnlocked = course.IsCourseCompleted && allModulesCompleted;

            if (certificateUnlocked)
            {
                var enrollment = course.Enrollments.FirstOrDefault(e => e.StudentId == userId);
                if (enrollment != null && string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                {
                    string prefix = userId.Length >= 6 ? userId[..6].ToUpperInvariant() : userId.ToUpperInvariant();
                    enrollment.CertificateCode = $"KIOT-{course.Id}-{prefix}";
                    await _context.SaveChangesAsync();
                }
            }

            await SyncDedicatedCourseReportTableAsync(courseId);

            string statusNote = !course.IsCourseCompleted
                ? "Module completed. Certificate will be available once faculty marks the course as Completed."
                : (certificateUnlocked ? "Course completed! Certificate is unlocked." : "Complete all remaining modules to unlock your certificate.");

            return Json(new
            {
                success = true,
                progressPercent,
                score = computedScore,
                maxMarks = lesson.MaxMarks,
                courseCompleted = certificateUnlocked,
                isCourseMarkedCompleted = course.IsCourseCompleted,
                message = statusNote
            });
        }

        [Authorize]
        public async Task<IActionResult> Certificate(int courseId)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login", "Account");

            var course = await _context.Courses
                .Include(c => c.Instructor)
                .Include(c => c.Lessons)
                .Include(c => c.Enrollments)
                    .ThenInclude(e => e.Student)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();

            if (!course.IsCourseCompleted && !User.IsInRole("Admin"))
            {
                TempData["CourseAccessError"] = "Certificate is not available yet because the faculty has not marked this course as Completed.";
                return RedirectToAction(nameof(Learn), new { id = courseId });
            }

            var enrollment = course.Enrollments.FirstOrDefault(e => e.StudentId == user.Id);
            if (enrollment == null && !User.IsInRole("Admin"))
                return RedirectToAction(nameof(Index));

            var lessonIds = course.Lessons.Select(l => l.Id).ToList();
            var completedCount = await _context.LessonProgresses
                .Where(lp => lp.StudentId == user.Id && lessonIds.Contains(lp.LessonId))
                .Select(lp => lp.LessonId)
                .Distinct()
                .CountAsync();

            if ((!course.Lessons.Any() || completedCount < course.Lessons.Count) && !User.IsInRole("Admin"))
            {
                TempData["CourseAccessError"] = "Complete all course modules first to unlock your certificate.";
                return RedirectToAction(nameof(Learn), new { id = courseId });
            }

            if (enrollment != null)
            {
                if (string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                {
                    string prefix = user.Id.Length >= 6 ? user.Id[..6].ToUpperInvariant() : user.Id.ToUpperInvariant();
                    enrollment.CertificateCode = $"KIOT-{course.Id}-{prefix}";
                    await _context.SaveChangesAsync();
                }
                enrollment.Course ??= course;
                enrollment.Student ??= user;
                ViewBag.StudentName = user.FullName;
                ViewBag.CertificateCode = enrollment.CertificateCode;
                return View(enrollment);
            }

            var adminEnrollment = new Enrollment
            {
                CourseId = course.Id,
                Course = course,
                StudentId = user.Id,
                Student = user,
                CertificateCode = $"KIOT-{course.Id}-ADMIN"
            };
            ViewBag.StudentName = user.FullName;
            ViewBag.CertificateCode = adminEnrollment.CertificateCode;
            return View(adminEnrollment);
        }

        [Authorize(Roles = "Instructor,Admin")]
        public IActionResult Create()
        {
            return View();
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Course course, IFormFile? thumbnailFile)
        {
            var user = await _userManager.GetUserAsync(User);
            course.InstructorId = user!.Id;
            course.IsCourseCompleted = false;

            if (thumbnailFile != null && thumbnailFile.Length > 0)
            {
                var uploadsFolder = Path.Combine(_env.WebRootPath, "uploads");
                Directory.CreateDirectory(uploadsFolder);
                var uniqueFileName = $"{Guid.NewGuid()}_{Path.GetFileName(thumbnailFile.FileName)}";
                var fullPath = Path.Combine(uploadsFolder, uniqueFileName);
                using (var stream = new FileStream(fullPath, FileMode.Create))
                {
                    await thumbnailFile.CopyToAsync(stream);
                }
                course.ThumbnailUrl = "/uploads/" + uniqueFileName;
            }
            else if (string.IsNullOrWhiteSpace(course.ThumbnailUrl) || course.ThumbnailUrl.Contains("google.com/search"))
            {
                course.ThumbnailUrl = "/images/college_bg.png";
            }

            _context.Courses.Add(course);
            await _context.SaveChangesAsync();

            string targetDept = NormalizeDepartment(course.Category);
            if (targetDept != "OPEN ELECTIVE" && targetDept != "GENERAL")
            {
                var allStudents = (await _userManager.GetUsersInRoleAsync("Student")).DistinctBy(s => s.Id).ToList();
                int autoAdded = 0;
                foreach (var st in allStudents)
                {
                    var claims = await _userManager.GetClaimsAsync(st);
                    var claimDept = claims.FirstOrDefault(c => c.Type == "Department")?.Value;
                    string stDept = DetectStudentDepartment(st, claimDept);
                    if (string.Equals(stDept, targetDept, StringComparison.OrdinalIgnoreCase))
                    {
                        _context.Enrollments.Add(new Enrollment
                        {
                            CourseId = course.Id,
                            StudentId = st.Id,
                            EnrolledDate = DateTime.UtcNow
                        });
                        autoAdded++;
                    }
                }
                if (autoAdded > 0)
                {
                    await _context.SaveChangesAsync();
                }
                TempData["EnrollMessage"] = $"Course published! {autoAdded} registered {targetDept} student(s) were automatically added. Click '+ Add Students' to add more from any department.";
            }
            else
            {
                TempData["EnrollMessage"] = "Open Elective course published! Click '+ Add Students' below to pick students from any department.";
            }

            await SyncDedicatedCourseReportTableAsync(course.Id);
            return RedirectToAction(nameof(Details), new { id = course.Id });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddSelectedStudents(int courseId, List<string>? selectedStudentIds)
        {
            var course = await _context.Courses
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            if (selectedStudentIds == null || !selectedStudentIds.Any())
            {
                TempData["EnrollMessage"] = "Error: Please select at least one student from the department list.";
                return RedirectToAction(nameof(Details), new { id = courseId });
            }

            var alreadyEnrolledIds = course.Enrollments.Select(e => e.StudentId).ToHashSet();
            int addedCount = 0;
            foreach (var stId in selectedStudentIds.Distinct())
            {
                if (!alreadyEnrolledIds.Contains(stId))
                {
                    _context.Enrollments.Add(new Enrollment
                    {
                        CourseId = courseId,
                        StudentId = stId,
                        EnrolledDate = DateTime.UtcNow
                    });
                    alreadyEnrolledIds.Add(stId);
                    addedCount++;
                }
            }

            if (addedCount > 0)
            {
                await _context.SaveChangesAsync();
                await SyncDedicatedCourseReportTableAsync(courseId);
            }

            TempData["EnrollMessage"] = $"{addedCount} student(s) added to '{course.Title}'.";
            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddStudentsByEmail(int courseId, string studentIdentifiers)
        {
            var course = await _context.Courses
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            if (string.IsNullOrWhiteSpace(studentIdentifiers))
            {
                TempData["EnrollMessage"] = "Error: Please enter at least one student college email or roll prefix (e.g., 2k23ece, 2k23cse123, 2k23mech).";
                return RedirectToAction(nameof(Details), new { id = courseId });
            }

            var tokens = studentIdentifiers
                .Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim().ToLowerInvariant())
                .Where(t => !string.IsNullOrEmpty(t))
                .Distinct()
                .ToList();

            var allStudents = (await _userManager.GetUsersInRoleAsync("Student")).DistinctBy(s => s.Id).ToList();
            var alreadyEnrolledIds = course.Enrollments.Select(e => e.StudentId).ToHashSet();
            int addedCount = 0;
            var unmatchedTokens = new List<string>();

            foreach (var token in tokens)
            {
                var matchedStudents = allStudents.Where(s =>
                {
                    string email = (s.Email ?? "").ToLowerInvariant();
                    return email == token || email.StartsWith(token);
                }).ToList();

                if (!matchedStudents.Any())
                {
                    unmatchedTokens.Add(token);
                    continue;
                }

                foreach (var st in matchedStudents)
                {
                    if (!alreadyEnrolledIds.Contains(st.Id))
                    {
                        _context.Enrollments.Add(new Enrollment
                        {
                            CourseId = courseId,
                            StudentId = st.Id,
                            EnrolledDate = DateTime.UtcNow
                        });
                        alreadyEnrolledIds.Add(st.Id);
                        addedCount++;
                    }
                }
            }

            if (addedCount > 0)
            {
                await _context.SaveChangesAsync();
                await SyncDedicatedCourseReportTableAsync(courseId);
            }

            string msg = $"{addedCount} student(s) added to '{course.Title}'.";
            if (unmatchedTokens.Any())
            {
                msg += $" No registered students matched: {string.Join(", ", unmatchedTokens)}.";
            }
            TempData["EnrollMessage"] = msg;
            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveStudentFromCourse(int courseId, string studentId)
        {
            var course = await _context.Courses.FindAsync(courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            var enrollment = await _context.Enrollments
                .FirstOrDefaultAsync(e => e.CourseId == courseId && e.StudentId == studentId);
            if (enrollment != null)
            {
                _context.Enrollments.Remove(enrollment);
                await _context.SaveChangesAsync();
                await SyncDedicatedCourseReportTableAsync(courseId);
                TempData["EnrollMessage"] = "Student removed from this course.";
            }

            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearAllStudentsFromCourse(int courseId)
        {
            var course = await _context.Courses
                .Include(c => c.Enrollments)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            if (course.Enrollments.Any())
            {
                _context.Enrollments.RemoveRange(course.Enrollments);
                await _context.SaveChangesAsync();
                await SyncDedicatedCourseReportTableAsync(courseId);
                TempData["EnrollMessage"] = "All students cleared from this course. Click '+ Add Students' to select students by department.";
            }

            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        public async Task<IActionResult> UploadNoteImage(IFormFile imageFile)
        {
            if (imageFile == null || imageFile.Length == 0)
                return Json(new { success = false, message = "No image received." });

            var uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "notes");
            Directory.CreateDirectory(uploadsFolder);
            var ext = Path.GetExtension(imageFile.FileName);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            var uniqueFileName = $"{Guid.NewGuid()}{ext}";
            var fullPath = Path.Combine(uploadsFolder, uniqueFileName);

            using (var stream = new FileStream(fullPath, FileMode.Create))
            {
                await imageFile.CopyToAsync(stream);
            }

            return Json(new { success = true, url = $"/uploads/notes/{uniqueFileName}" });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        [RequestSizeLimit(524288000)]
        public async Task<IActionResult> AddLesson(
            int courseId,
            string? unitLabel,
            string title,
            string? contentDescription,
            string fileType,
            IFormFile? mediaFile,
            bool hasAssessment,
            bool isCourseCompleted,
            List<string>? questionTexts,
            List<string>? optionAs,
            List<string>? optionBs,
            List<string>? optionCs,
            List<string>? optionDs,
            List<string>? correctOptions,
            List<int>? questionMarks)
        {
            var course = await _context.Courses.FindAsync(courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            string? savedFilePath = null;
            if (mediaFile != null && mediaFile.Length > 0)
            {
                var uploadsFolder = Path.Combine(_env.WebRootPath, "uploads");
                Directory.CreateDirectory(uploadsFolder);
                var uniqueFileName = $"{Guid.NewGuid()}_{Path.GetFileName(mediaFile.FileName)}";
                var fullPath = Path.Combine(uploadsFolder, uniqueFileName);
                using (var stream = new FileStream(fullPath, FileMode.Create))
                {
                    await mediaFile.CopyToAsync(stream);
                }
                savedFilePath = "/uploads/" + uniqueFileName;
                if (Path.GetExtension(mediaFile.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    fileType = "Document";
                }
            }

            var questionsList = new List<AssessmentQuestion>();
            if (hasAssessment && questionTexts != null)
            {
                for (int i = 0; i < questionTexts.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(questionTexts[i])) continue;
                    int marks = (questionMarks != null && i < questionMarks.Count && questionMarks[i] > 0)
                        ? questionMarks[i]
                        : 5;
                    questionsList.Add(new AssessmentQuestion
                    {
                        QuestionText = questionTexts[i].Trim(),
                        OptionA = (optionAs != null && i < optionAs.Count) ? optionAs[i] ?? "" : "",
                        OptionB = (optionBs != null && i < optionBs.Count) ? optionBs[i] ?? "" : "",
                        OptionC = (optionCs != null && i < optionCs.Count) ? optionCs[i] ?? "" : "",
                        OptionD = (optionDs != null && i < optionDs.Count) ? optionDs[i] ?? "" : "",
                        CorrectOption = (correctOptions != null && i < correctOptions.Count) ? correctOptions[i] ?? "A" : "A",
                        Marks = marks
                    });
                }
            }

            string cleanTitle = (title ?? string.Empty).Trim();
            string finalTitle = string.IsNullOrWhiteSpace(unitLabel)
                ? cleanTitle
                : $"{unitLabel.Trim()} - {cleanTitle}";

            var lessonCount = await _context.Lessons.CountAsync(l => l.CourseId == courseId);
            var lesson = new Lesson
            {
                CourseId = courseId,
                Title = finalTitle,
                ContentDescription = contentDescription ?? string.Empty,
                FileType = fileType,
                FileUrl = savedFilePath,
                OrderIndex = lessonCount + 1,
                HasAssessment = questionsList.Any(),
                MaxMarks = questionsList.Sum(q => q.Marks),
                Questions = questionsList
            };

            if (questionsList.Any() && isCourseCompleted)
            {
                course.IsCourseCompleted = true;
            }
            _context.Lessons.Add(lesson);
            await _context.SaveChangesAsync();
            await SyncDedicatedCourseReportTableAsync(courseId);

            TempData["EnrollMessage"] = course.IsCourseCompleted
                ? $"Module '{finalTitle}' added and course is marked as COMPLETED."
                : $"Module '{finalTitle}' added. Course remains IN PROGRESS until marked Completed.";
            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        public async Task<IActionResult> DeleteLesson(int lessonId, int courseId)
        {
            var course = await _context.Courses.FindAsync(courseId);
            if (course == null) return NotFound();
            if (!CanManageCourse(course)) return Forbid();

            var lesson = await _context.Lessons
                .Include(l => l.Questions)
                .FirstOrDefaultAsync(l => l.Id == lessonId);
            if (lesson != null)
            {
                var relatedEvents = _context.CalendarEvents.Where(e => e.LessonId == lessonId);
                var progresses = _context.LessonProgresses.Where(lp => lp.LessonId == lessonId);
                _context.CalendarEvents.RemoveRange(relatedEvents);
                _context.LessonProgresses.RemoveRange(progresses);
                _context.AssessmentQuestions.RemoveRange(lesson.Questions);
                _context.Lessons.Remove(lesson);
                await _context.SaveChangesAsync();
                await SyncDedicatedCourseReportTableAsync(courseId);
            }

            return RedirectToAction(nameof(Details), new { id = courseId });
        }

        [HttpPost]
        [Authorize(Roles = "Instructor,Admin")]
        public async Task<IActionResult> DeleteCourse(int courseId)
        {
            var course = await _context.Courses
                .Include(c => c.Enrollments)
                .Include(c => c.Lessons)
                    .ThenInclude(l => l.Questions)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course != null)
            {
                if (!CanManageCourse(course)) return Forbid();

                string tableName = GetCourseReportTableName(course);
                string dropSql = $@"
                    IF OBJECT_ID('dbo.[{tableName}]', 'U') IS NOT NULL
                        DROP TABLE dbo.[{tableName}];";
                await _context.Database.ExecuteSqlRawAsync(dropSql);

                var lessonIds = course.Lessons.Select(l => l.Id).ToList();
                var calendarEvents = _context.CalendarEvents.Where(e =>
                    e.CourseId == courseId || (e.LessonId.HasValue && lessonIds.Contains(e.LessonId.Value)));
                var progresses = _context.LessonProgresses.Where(lp => lessonIds.Contains(lp.LessonId));
                var allQuestions = course.Lessons.SelectMany(l => l.Questions).ToList();

                _context.CalendarEvents.RemoveRange(calendarEvents);
                _context.LessonProgresses.RemoveRange(progresses);
                _context.AssessmentQuestions.RemoveRange(allQuestions);
                _context.Lessons.RemoveRange(course.Lessons);
                _context.Enrollments.RemoveRange(course.Enrollments);
                _context.Courses.Remove(course);
                await _context.SaveChangesAsync();
            }

            return RedirectToAction(nameof(Index));
        }

        [AcceptVerbs("GET", "POST")]
        [Authorize(Roles = "Instructor,Admin")]
        public async Task<IActionResult> DownloadCourseReport(int courseId, int? lessonId = null, string? reportScope = null, string? format = "csv")
        {
            var courseCheck = await _context.Courses.FindAsync(courseId);
            if (courseCheck == null) return NotFound();
            if (!CanManageCourse(courseCheck)) return Forbid();

            try
            {
                await SyncDedicatedCourseReportTableAsync(courseId);
            }
            catch
            {
            }

            var course = await _context.Courses
                .Include(c => c.Lessons.OrderBy(l => l.OrderIndex))
                    .ThenInclude(l => l.Questions)
                .Include(c => c.Enrollments)
                    .ThenInclude(e => e.Student)
                .FirstOrDefaultAsync(c => c.Id == courseId);
            if (course == null) return NotFound();

            var courseLessonIds = course.Lessons.Select(l => l.Id).ToList();
            var allProgress = await _context.LessonProgresses
                .Where(lp => courseLessonIds.Contains(lp.LessonId))
                .ToListAsync();

            var uniqueEnrollments = course.Enrollments
                .Where(e => e.Student != null)
                .GroupBy(e => e.StudentId)
                .Select(g => g.First())
                .OrderBy(e => e.Student!.FullName)
                .ToList();

            var studentDeptLookup = new Dictionary<string, string>();
            foreach (var enr in uniqueEnrollments)
            {
                var st = enr.Student!;
                var claims = await _userManager.GetClaimsAsync(st);
                var claimDept = claims.FirstOrDefault(c => c.Type == "Department")?.Value;
                studentDeptLookup[st.Id] = DetectStudentDepartment(st, claimDept);
            }

            string safeCourseName = string.Concat(course.Title.Split(Path.GetInvalidFileNameChars())).Replace(" ", "_");
            bool wantPdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);

            int totalLessons = course.Lessons.Count;
            int totalMarksAllocated = course.Lessons.Where(l => l.HasAssessment).Sum(l => l.MaxMarks);
            var assessmentLessons = course.Lessons
                .Where(l => l.HasAssessment && l.Questions.Any())
                .OrderBy(l => l.OrderIndex)
                .ToList();

            string courseStatusLabel = course.IsCourseCompleted ? "Completed" : "Not Completed";

            if (wantPdf)
            {
                var pdfHeaders = new List<string>
                {
                    "Student Name",
                    "Email",
                    "Dept",
                    "Modules",
                    "%"
                };

                for (int i = 0; i < assessmentLessons.Count; i++)
                {
                    pdfHeaders.Add($"A{i + 1}: {assessmentLessons[i].Title}");
                }

                pdfHeaders.Add("Obtained");
                pdfHeaders.Add("Max Marks");
                pdfHeaders.Add("Certificate");

                var pdfRows = new List<List<string>>();
                foreach (var enrollment in uniqueEnrollments)
                {
                    var student = enrollment.Student!;
                    var studentProgs = allProgress.Where(p => p.StudentId == student.Id).ToList();
                    int completedCount = studentProgs.Count;
                    int pct = totalLessons > 0 ? (int)((double)completedCount / totalLessons * 100) : 0;
                    int totalMarksObtained = studentProgs.Where(p => p.AssessmentScore.HasValue).Sum(p => p.AssessmentScore!.Value);
                    string dept = studentDeptLookup.TryGetValue(student.Id, out var d) ? d : "General";
                    string certCode = (course.IsCourseCompleted && !string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                        ? enrollment.CertificateCode
                        : "Locked";

                    var rowCells = new List<string>
                    {
                        student.FullName ?? "",
                        student.Email ?? "",
                        dept,
                        $"{completedCount}/{totalLessons}",
                        $"{pct}%"
                    };

                    foreach (var al in assessmentLessons)
                    {
                        var aProg = studentProgs.FirstOrDefault(p => p.LessonId == al.Id);
                        string val = aProg?.AssessmentScore.HasValue == true
                            ? $"{aProg.AssessmentScore.Value}/{al.MaxMarks}"
                            : "Not Attempted";
                        rowCells.Add(val);
                    }

                    rowCells.Add(totalMarksObtained.ToString());
                    rowCells.Add(totalMarksAllocated.ToString());
                    rowCells.Add(certCode);
                    pdfRows.Add(rowCells);
                }

                byte[] pdfBytes = BuildTabularReportPdf(
                    course.Title ?? "Course Report",
                    $"Status: {courseStatusLabel} | Total Modules: {totalLessons} | Total Allocated Marks: {totalMarksAllocated} | Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}",
                    pdfHeaders,
                    pdfRows);

                return File(pdfBytes, "application/pdf", $"{safeCourseName}_Course_Report.pdf");
            }

            var csv = new StringBuilder();
            var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

            var headerBuilder = new StringBuilder(
                "Course Name,Course Completed Status,Student Name,Email,Department,Completed Modules,Total Modules,Completion Percentage");

            for (int i = 0; i < assessmentLessons.Count; i++)
            {
                var al = assessmentLessons[i];
                string cleanTitle = al.Title.Replace("\"", "\"\"");
                headerBuilder.Append($",\"Assessment {i + 1}: {cleanTitle}\"");
            }

            headerBuilder.Append(",Total Assessment Marks Obtained (All Modules),Total Assessment Marks Allocated,Certificate Code");
            csv.AppendLine(headerBuilder.ToString());

            foreach (var enrollment in uniqueEnrollments)
            {
                var student = enrollment.Student!;
                var studentProgs = allProgress.Where(p => p.StudentId == student.Id).ToList();
                int completedCount = studentProgs.Count;
                int pct = totalLessons > 0 ? (int)((double)completedCount / totalLessons * 100) : 0;
                int totalMarksObtained = studentProgs.Where(p => p.AssessmentScore.HasValue).Sum(p => p.AssessmentScore!.Value);
                string dept = studentDeptLookup.TryGetValue(student.Id, out var d) ? d : "General";
                string certCode = (course.IsCourseCompleted && !string.IsNullOrWhiteSpace(enrollment.CertificateCode))
                    ? enrollment.CertificateCode
                    : "Locked";

                var rowBuilder = new StringBuilder();
                rowBuilder.Append($"\"{course.Title.Replace("\"", "\"\"")}\",\"{courseStatusLabel}\",\"{(student.FullName ?? "").Replace("\"", "\"\"")}\",\"{(student.Email ?? "").Replace("\"", "\"\"")}\",\"{dept}\",{completedCount},{totalLessons},{pct}%");

                foreach (var al in assessmentLessons)
                {
                    var aProg = studentProgs.FirstOrDefault(p => p.LessonId == al.Id);
                    string singleScoreCell = aProg?.AssessmentScore.HasValue == true
                        ? $"\"=\"\"{aProg.AssessmentScore.Value}/{al.MaxMarks}\"\"\""
                        : "Not Attempted";
                    rowBuilder.Append($",{singleScoreCell}");
                }

                rowBuilder.Append($",{totalMarksObtained},{totalMarksAllocated},\"{certCode}\"");
                csv.AppendLine(rowBuilder.ToString());
            }

            return File(utf8WithBom.GetBytes(csv.ToString()), "text/csv", $"{safeCourseName}_Course_Report.csv");
        }
    }
}