using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LearningManagementSystem.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LearningManagementSystem.Controllers
{
    [Authorize]
    public class AiChatController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ApplicationDbContext _context;

        private static readonly HttpClient _httpClient = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        public AiChatController(IConfiguration config, ApplicationDbContext context)
        {
            _config = config;
            _context = context;
        }

        [HttpGet]
        public async Task<IActionResult> Index(int? courseId = null)
        {
            var courses = await _context.Courses
                .OrderBy(c => c.Title)
                .ToListAsync();

            ViewBag.Courses = courses;
            ViewBag.SelectedCourseId = courseId;
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Ask(string message, int? courseId = null, int? lessonId = null)
        {
            if (string.IsNullOrWhiteSpace(message))
                return Json(new { success = false, reply = "Please enter a question." });

            var apiKey = _config["Gemini:ApiKey"]?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey) || apiKey == "YOUR_GEMINI_API_KEY")
                return Json(new { success = false, reply = "Please paste your Gemini ApiKey in appsettings.json." });

            string systemPrompt = "You are the built-in KIOT LMS AI Tutor for Knowledge Institute of Technology. Give clear, concise, student-friendly explanations.";

            if (courseId.HasValue)
            {
                var course = await _context.Courses
                    .Include(c => c.Lessons)
                    .FirstOrDefaultAsync(c => c.Id == courseId.Value);

                if (course != null)
                {
                    systemPrompt += $"\nCurrent Course: {course.Title} ({course.Category}).";

                    var lesson = lessonId.HasValue
                        ? course.Lessons.FirstOrDefault(l => l.Id == lessonId.Value)
                        : course.Lessons.FirstOrDefault();

                    if (lesson != null)
                    {
                        string cleanNotes = Regex.Replace(lesson.ContentDescription ?? "", "<.*?>", " ").Trim();
                        if (cleanNotes.Length > 3500) cleanNotes = cleanNotes[..3500];
                        systemPrompt += $"\nCurrent Unit: {lesson.Title}\nUnit Notes: {cleanNotes}";
                    }
                }
            }

            string prompt = $"{systemPrompt}\n\nUser Question: {message}";
            string[] models = { "gemini-3.5-flash-lite", "gemini-3.8-flash", "gemini-4-hydrogen" };
            string lastError = "Unable to get a response.";

            foreach (var model in models)
            {
                try
                {
                    string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={apiKey}";

                    var payload = new
                    {
                        contents = new[]
                        {
                            new
                            {
                                parts = new[] { new { text = prompt } }
                            }
                        }
                    };

                    var jsonContent = new StringContent(
                        JsonSerializer.Serialize(payload),
                        Encoding.UTF8,
                        "application/json"
                    );

                    using var response = await _httpClient.PostAsync(url, jsonContent);
                    string responseBody = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(responseBody);
                        if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
                            candidates.GetArrayLength() > 0)
                        {
                            var text = candidates[0]
                                .GetProperty("content")
                                .GetProperty("parts")[0]
                                .GetProperty("text")
                                .GetString();

                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                return Json(new { success = true, reply = text });
                            }
                        }
                    }
                    else
                    {
                        using var errDoc = JsonDocument.Parse(responseBody);
                        if (errDoc.RootElement.TryGetProperty("error", out var errObj) &&
                            errObj.TryGetProperty("message", out var msgProp))
                        {
                            lastError = msgProp.GetString() ?? response.StatusCode.ToString();
                        }
                        else
                        {
                            lastError = $"HTTP {(int)response.StatusCode}";
                        }
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            return Json(new { success = false, reply = "AI Tutor: " + lastError });
        }
    }
}