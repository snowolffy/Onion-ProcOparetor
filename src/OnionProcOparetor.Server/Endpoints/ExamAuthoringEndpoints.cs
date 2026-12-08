using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Exam;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.ExamEndpointHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record ExamBankRequest(string? Name, string? Description);
record ExamOptionRequest(int? Id, string? Text, string? Image);
record ExamQuestionRequest(
    string? Type, string? Category, string? Text, string? Image, double? Points, bool? MultiSelect,
    List<ExamOptionRequest>? Options, List<int>? CorrectOptionIds, bool? TrueFalseAnswer,
    List<string>? AcceptedAnswers, string? Explanation);
record ExamImportRequest(string? Csv, bool DryRun = false, bool SkipInvalid = false,
    string? FileBase64 = null, string? Sheet = null, string? DefaultCategory = null);
record ExamSourceRequest(string? Kind, int BankId, int? QuestionId, string? Category, int? PickCount);
record ExamSetRequest(
    string? Title, string? Description, int? DurationMinutes, string? IdentityMode, string? ScoreVisibility,
    bool? ShuffleQuestions, bool? ShuffleOptions, bool? NoBacktrack,
    bool? CollectFilesOnEnd, string? CollectFolder, string? CollectPattern,
    List<ExamSourceRequest>? Sources, bool? ProctorCanSeeResults = null, bool? ShowLogo = null, string? HeaderColor = null);
record ExamShareRequest(List<string>? Usernames);

/// <summary>
/// ฝั่งครู: คลังโจทย์ / โจทย์ / รูป / นำเข้า CSV / ชุดสอบ (M1-1, 2026-11-10)
/// ทุกเส้นทางอยู่ใต้ /api/exam (โมดูลปิด = ตอบ module_disabled) · Admin/Teacher เท่านั้น (Proctor ไม่มีสิทธิ์)
/// สิทธิ์: คลัง = เจ้าของ + Admin · ชุดสอบ = เจ้าของ + ครูที่แชร์ให้ + Admin (ลบชุด/แก้รายชื่อแชร์ = เจ้าของ + Admin)
/// </summary>
public static class ExamAuthoringEndpoints
{
    public static WebApplication MapExamAuthoringEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/exam");

        // ================= คลังโจทย์ =================
        g.MapGet("/banks", async (HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;

            var banks = await db.QuestionBanks.AsNoTracking().ToListAsync();
            var counts = await db.Questions.GroupBy(q => q.BankId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
            return Results.Ok(banks
                .Where(b => ExamLogic.CanAccessBank(admin!, b))
                .OrderBy(b => b.Name)
                .Select(b => new { b.Id, b.Name, b.Description, b.OwnerUsername, questionCount = counts.GetValueOrDefault(b.Id), b.CreatedAt, b.UpdatedAt }));
        });

        g.MapPost("/banks", async (ExamBankRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            if (string.IsNullOrWhiteSpace(req.Name)) return Bad("invalid", "ต้องตั้งชื่อคลังโจทย์");

            var bank = new QuestionBank { Name = req.Name.Trim(), Description = req.Description?.Trim(), OwnerUsername = admin!.Username };
            db.QuestionBanks.Add(bank);
            await db.SaveChangesAsync();
            return Results.Ok(new { bank.Id, bank.Name, bank.Description, bank.OwnerUsername });
        });

        g.MapPut("/banks/{id:int}", async (int id, ExamBankRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.FindAsync(id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();
            if (string.IsNullOrWhiteSpace(req.Name)) return Bad("invalid", "ต้องตั้งชื่อคลังโจทย์");

            bank.Name = req.Name.Trim();
            bank.Description = req.Description?.Trim();
            bank.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { bank.Id, bank.Name, bank.Description });
        });

        g.MapDelete("/banks/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.FindAsync(id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();
            if (await db.ExamSetSources.AnyAsync(s => s.BankId == id))
                return Conflict("bank_in_use", "คลังนี้ถูกใช้ในชุดสอบ ต้องเอาออกจากชุดสอบก่อน");

            db.Questions.RemoveRange(db.Questions.Where(q => q.BankId == id));
            db.QuestionBanks.Remove(bank);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        });

        // ================= โจทย์ =================
        g.MapGet("/banks/{id:int}/questions", async (int id, string? category, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();

            var q = db.Questions.AsNoTracking().Where(x => x.BankId == id);
            if (!string.IsNullOrWhiteSpace(category)) q = q.Where(x => x.Category == category);
            var list = await q.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
            return Results.Ok(list.Select(ToTeacherView));
        });

        g.MapPost("/banks/{id:int}/questions", async (int id, ExamQuestionRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamAssetStore assets) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.FindAsync(id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();

            var q = new Question { BankId = id };
            if (ApplyQuestion(q, req, assets) is { } err) return Bad("invalid_question", err);
            q.SortOrder = (await db.Questions.Where(x => x.BankId == id).MaxAsync(x => (int?)x.SortOrder) ?? 0) + 1;
            db.Questions.Add(q);
            bank.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ToTeacherView(q));
        });

        g.MapPut("/questions/{id:int}", async (int id, ExamQuestionRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamAssetStore assets) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var q = await db.Questions.FindAsync(id);
            if (q is null) return NotFound("ไม่พบโจทย์");
            var bank = await db.QuestionBanks.FindAsync(q.BankId);
            if (bank is null || !ExamLogic.CanAccessBank(admin!, bank)) return Forbid();
            // แก้โจทย์ที่ผู้สอบกำลังทำอยู่ในรอบที่ยังไม่จบ = เนื้อหาเปลี่ยนกลางสอบ จึงไม่ให้
            if (await QuestionInLiveRoundAsync(db, id)) return Conflict("question_in_live_round", "โจทย์ข้อนี้อยู่ในรอบสอบที่ยังไม่จบ แก้ไม่ได้");

            if (ApplyQuestion(q, req, assets) is { } err) return Bad("invalid_question", err);
            q.UpdatedAt = DateTime.UtcNow;
            bank.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ToTeacherView(q));
        });

        g.MapDelete("/questions/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var q = await db.Questions.FindAsync(id);
            if (q is null) return NotFound("ไม่พบโจทย์");
            var bank = await db.QuestionBanks.FindAsync(q.BankId);
            if (bank is null || !ExamLogic.CanAccessBank(admin!, bank)) return Forbid();
            if (await db.ExamSetSources.AnyAsync(s => s.QuestionId == id))
                return Conflict("question_in_use", "โจทย์ข้อนี้ถูกเลือกไว้ในชุดสอบ ต้องเอาออกจากชุดสอบก่อน");
            // ผู้สอบเคยได้ข้อนี้แล้ว (ผลสอบอ้างถึง) ลบไม่ได้ เพื่อรักษาประวัติคะแนน
            var usedByAttempt = (await db.ExamAttempts.Select(a => a.QuestionOrder).ToListAsync()).Any(o => o.Contains(id));
            if (usedByAttempt) return Conflict("question_used_in_results", "โจทย์ข้อนี้ถูกใช้ในผลสอบแล้ว ลบไม่ได้");

            db.Questions.Remove(q);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        });

        // ---- นำเข้า CSV / Excel (.xlsx) - body: csv (ข้อความ) หรือ fileBase64 (ไบต์ .xlsx) + sheet + defaultCategory (รูปแบบคอลัมน์ดู ExamCsvImporter) ----
        async Task<IResult> ImportAsync(int id, ExamImportRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db)
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.FindAsync(id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();

            ExamCsvImporter.Result result;
            string? sheetName = null;
            List<string> sheets = new();
            if (!string.IsNullOrEmpty(req.FileBase64))
            {
                byte[] bytes;
                try { bytes = Convert.FromBase64String(req.FileBase64); }
                catch (FormatException) { return Bad("invalid", "ข้อมูลไฟล์ไม่ถูกต้อง"); }
                if (bytes.Length > SpreadsheetFile.MaxBytes) return Bad("too_large", "ไฟล์ใหญ่เกิน 8 MB");
                if (!SpreadsheetFile.IsXlsx(bytes)) return Bad("invalid", "ไฟล์นี้ไม่ใช่ Excel (.xlsx) · ถ้าเป็นไฟล์เก่า .xls ให้ Save As เป็น .xlsx ก่อน");
                try
                {
                    var (rows, name, all) = SpreadsheetFile.ReadRows(bytes, req.Sheet);
                    sheetName = name;
                    sheets = all;
                    result = ExamCsvImporter.ParseRows(rows, id, req.DefaultCategory);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Bad("invalid", "เปิดไฟล์ Excel ไม่ได้ (ไฟล์เสียหรือมีรหัสผ่าน)");
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(req.Csv)) return Bad("invalid", "ไม่มีข้อมูลไฟล์");
                if (req.Csv.Length > 4_000_000) return Bad("too_large", "ไฟล์ CSV ใหญ่เกิน 4 MB");
                result = ExamCsvImporter.Parse(req.Csv, id, req.DefaultCategory);
            }

            var report = new
            {
                totalRows = result.TotalRows,
                validRows = result.Questions.Count,
                errors = result.Errors.Select(e => new { row = e.Row, message = e.Message }),
                rows = result.Preview,
                sheet = sheetName,
                sheets
            };

            if (req.DryRun) return Results.Ok(new { imported = 0, dryRun = true, report });
            if (result.Errors.Count > 0 && !req.SkipInvalid)
                return Results.BadRequest(new { error = "csv_has_errors", message = "ไฟล์มีแถวที่ไม่ถูกต้อง ไม่ได้นำเข้าอะไรเลย (ส่ง skipInvalid=true เพื่อนำเข้าเฉพาะแถวที่ถูก)", report });
            if (result.Questions.Count == 0)
                return Results.BadRequest(new { error = "csv_empty", message = "ไม่มีแถวที่นำเข้าได้", report });

            var baseOrder = await db.Questions.Where(x => x.BankId == id).MaxAsync(x => (int?)x.SortOrder) ?? 0;
            foreach (var q in result.Questions) q.SortOrder += baseOrder;
            db.Questions.AddRange(result.Questions);
            bank.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { imported = result.Questions.Count, dryRun = false, report });
        }
        g.MapPost("/banks/{id:int}/import-csv", ImportAsync); // ชื่อเดิม (ใช้ได้ทั้ง CSV และ Excel)
        g.MapPost("/banks/{id:int}/import", ImportAsync);

        // ไฟล์ตัวอย่าง .xlsx (ชีต "โจทย์" + "คำอธิบาย") · ส่งออกทั้งคลังเป็น .xlsx รูปแบบเดียวกัน (นำเข้ากลับได้)
        g.MapGet("/import-sample.xlsx", async (HttpRequest request, CoreDbContext core) =>
        {
            var (_, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            return Results.File(ExamExcel.BuildSample(), SpreadsheetFile.XlsxContentType, "exam-questions-sample.xlsx");
        });

        g.MapGet("/banks/{id:int}/export.xlsx", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var bank = await db.QuestionBanks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
            if (bank is null) return NotFound("ไม่พบคลังโจทย์");
            if (!ExamLogic.CanAccessBank(admin!, bank)) return Forbid();
            var questions = await db.Questions.AsNoTracking().Where(q => q.BankId == id).ToListAsync();
            return Results.File(ExamExcel.BuildBankExport(questions), SpreadsheetFile.XlsxContentType, $"exam-bank-{id}.xlsx");
        });

        // ================= รูป =================
        // อัปโหลด multipart field "file" (PNG/JPG/GIF/WEBP ≤ 5 MB) คืนชื่อไฟล์ (ใส่ใน question.image / option.image)
        g.MapPost("/assets", async (HttpRequest request, CoreDbContext core, ExamAssetStore assets) =>
        {
            var (_, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            if (!request.HasFormContentType) return Bad("invalid", "ต้องส่งเป็น multipart/form-data");
            // Kestrel จำกัด body 4MB ทั้ง Server (Program.cs) - ขยายเฉพาะ endpoint นี้ให้พอดีรูปสูงสุด + overhead ของ multipart
            // ต้องตั้งก่อนอ่าน body (ดูแบบเดียวกันที่ FileTransferEndpoints)
            var sizeFeature = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is not null && !sizeFeature.IsReadOnly) sizeFeature.MaxRequestBodySize = ExamAssetStore.MaxBytes + 256 * 1024;
            IFormCollection form;
            try { form = await request.ReadFormAsync(); }
            catch (Exception) { return Results.Json(new { error = "too_large", message = $"ไฟล์ใหญ่เกิน {ExamAssetStore.MaxBytes / 1024 / 1024} MB" }, statusCode: 413); }
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Bad("invalid", "ไม่พบไฟล์");
            if (file.Length > ExamAssetStore.MaxBytes) return Bad("too_large", $"ไฟล์ใหญ่เกิน {ExamAssetStore.MaxBytes / 1024 / 1024} MB");

            await using var stream = file.OpenReadStream();
            var (name, error) = await assets.SaveAsync(stream);
            return name is null ? Bad("invalid_image", error ?? "บันทึกรูปไม่สำเร็จ") : Results.Ok(new { name, url = $"/api/exam/assets/{name}" });
        });

        // ================= โลโก้ชุดสอบ (P2-E3) =================
        // อัปโหลด multipart field "file" (PNG/JPG ≤ 512 KB) เก็บเป็น bytes ใน exam.db · เปิด/ปิดแสดงผลที่ PUT /sets/{id} (showLogo)
        g.MapPut("/sets/{id:int}/logo", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();
            if (!request.HasFormContentType) return Bad("invalid", "ต้องส่งเป็น multipart/form-data");
            var sizeFeature = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is not null && !sizeFeature.IsReadOnly) sizeFeature.MaxRequestBodySize = ExamLogic.MaxLogoBytes + 256 * 1024;
            IFormCollection form;
            try { form = await request.ReadFormAsync(); }
            catch (Exception) { return Results.Json(new { error = "too_large", message = $"โลโก้ต้องไม่เกิน {ExamLogic.MaxLogoBytes / 1024} KB" }, statusCode: 413); }
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Bad("invalid", "ไม่พบไฟล์");
            if (file.Length > ExamLogic.MaxLogoBytes) return Bad("too_large", $"โลโก้ต้องไม่เกิน {ExamLogic.MaxLogoBytes / 1024} KB");
            if (file.Length == 0) return Bad("invalid", "ไฟล์ว่าง");

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var ext = ExamAssetStore.DetectExtension(bytes);
            if (ext is not ("png" or "jpg")) return Bad("invalid_image", "โลโก้รองรับเฉพาะ PNG หรือ JPG");
            set.LogoData = bytes;
            set.LogoContentType = ExamAssetStore.ContentTypeOf("x." + ext);
            set.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { hasLogo = true, size = bytes.Length, contentType = set.LogoContentType, set.ShowLogo });
        });

        g.MapDelete("/sets/{id:int}/logo", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();
            set.LogoData = null;
            set.LogoContentType = null;
            set.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { hasLogo = false });
        });

        g.MapGet("/sets/{id:int}/logo", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();
            return set.LogoData is { Length: > 0 } d ? Results.File(d, set.LogoContentType ?? "image/png") : NotFound("ชุดสอบนี้ไม่มีโลโก้");
        });

        g.MapGet("/assets/{name}", async (string name, HttpRequest request, CoreDbContext core, ExamAssetStore assets) =>
        {
            var (_, fail) = await AuthorizeAsync(request, core, allowProctor: true);
            if (fail is not null) return fail;
            var path = assets.Resolve(name);
            return path is null ? NotFound("ไม่พบรูป") : Results.File(path, ExamAssetStore.ContentTypeOf(name));
        });

        // ================= ชุดสอบ =================
        g.MapGet("/sets", async (HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;

            // ไม่ดึง LogoData (ถึง 512 KB/ชุด) - ฉายเฉพาะฟิลด์ที่รายการใช้ · LogoContentType != null = มีโลโก้
            var sets = (await db.ExamSets.AsNoTracking().Select(s => new ExamSet
            {
                Id = s.Id, Title = s.Title, OwnerUsername = s.OwnerUsername, SharedWith = s.SharedWith, DurationMinutes = s.DurationMinutes,
                IdentityMode = s.IdentityMode, ScoreVisibility = s.ScoreVisibility, ShuffleQuestions = s.ShuffleQuestions,
                ShuffleOptions = s.ShuffleOptions, NoBacktrack = s.NoBacktrack, ProctorCanSeeResults = s.ProctorCanSeeResults,
                ShowLogo = s.ShowLogo, HeaderColor = s.HeaderColor, LogoContentType = s.LogoContentType, UpdatedAt = s.UpdatedAt
            }).ToListAsync()).Where(s => ExamLogic.CanAccessSet(admin!, s)).ToList();
            var ids = sets.Select(s => s.Id).ToList();
            var sources = await db.ExamSetSources.AsNoTracking().Where(s => ids.Contains(s.SetId)).ToListAsync();
            return Results.Ok(sets.OrderByDescending(s => s.UpdatedAt).Select(s => ToSetSummary(s, sources.Where(x => x.SetId == s.Id).ToList(), admin!)));
        });

        g.MapGet("/sets/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();

            var sources = await db.ExamSetSources.AsNoTracking().Where(s => s.SetId == id).OrderBy(s => s.SortOrder).ToListAsync();
            var qids = sources.Where(s => s.QuestionId != null).Select(s => s.QuestionId!.Value).ToList();
            var qtext = await db.Questions.AsNoTracking().Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, q => new { q.Text, q.Points });
            return Results.Ok(new
            {
                set = ToSetDetail(set, admin!),
                sources = sources.Select(s => new
                {
                    s.Id, kind = s.Kind.ToString(), s.BankId, s.QuestionId, s.Category, s.PickCount, s.SortOrder,
                    questionText = s.QuestionId is { } q && qtext.TryGetValue(q, out var t) ? t.Text : null,
                    questionPoints = s.QuestionId is { } q2 && qtext.TryGetValue(q2, out var t2) ? (double?)t2.Points : null
                })
            });
        });

        g.MapPost("/sets", async (ExamSetRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;

            var set = new ExamSet { OwnerUsername = admin!.Username };
            if (ApplySet(set, req) is { } err) return Bad("invalid_set", err);
            var sources = await BuildSourcesAsync(db, admin, req.Sources ?? new(), new List<ExamSetSource>());
            if (sources.Error is not null) return sources.Fail ?? Bad("invalid_sources", sources.Error);

            db.ExamSets.Add(set);
            await db.SaveChangesAsync();
            foreach (var s in sources.Items) s.SetId = set.Id;
            db.ExamSetSources.AddRange(sources.Items);
            await db.SaveChangesAsync();
            return Results.Ok(new { set = ToSetDetail(set, admin), sourceCount = sources.Items.Count });
        });

        g.MapPut("/sets/{id:int}", async (int id, ExamSetRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();
            if (await db.ExamRounds.AnyAsync(r => r.SetId == id && r.State != ExamRoundState.Ended))
                return Conflict("set_in_use", "ชุดสอบนี้มีรอบสอบที่ยังไม่จบ แก้ไม่ได้ (จบรอบก่อน)");

            // ผู้ใช้ตัดสิน 11 พ.ย.: ครูที่ได้รับแชร์แก้ชุดสอบได้ แต่เปลี่ยน "ผู้คุมสอบดูผลได้" ได้เฉพาะเจ้าของ/Admin
            if (req.ProctorCanSeeResults is bool wantProctor && wantProctor != set.ProctorCanSeeResults && !IsOwnerOrAdmin(admin!, set))
                return Forbid("เฉพาะเจ้าของชุดสอบหรือ Admin เปลี่ยน \"ผู้คุมสอบดูผลได้\" ได้");

            if (ApplySet(set, req) is { } err) return Bad("invalid_set", err);
            var existing = await db.ExamSetSources.Where(s => s.SetId == id).ToListAsync();
            if (req.Sources is not null)
            {
                var sources = await BuildSourcesAsync(db, admin!, req.Sources, existing);
                if (sources.Error is not null) return sources.Fail ?? Bad("invalid_sources", sources.Error);
                db.ExamSetSources.RemoveRange(existing);
                foreach (var s in sources.Items) s.SetId = id;
                db.ExamSetSources.AddRange(sources.Items);
            }
            set.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { set = ToSetDetail(set, admin!) });
        });

        g.MapPut("/sets/{id:int}/share", async (int id, ExamShareRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!IsOwnerOrAdmin(admin!, set)) return Forbid("เฉพาะเจ้าของชุดสอบหรือ Admin แก้รายชื่อแชร์ได้");

            var wanted = (req.Usernames ?? new()).Select(u => u?.Trim() ?? "").Where(u => u.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(u => !string.Equals(u, set.OwnerUsername, StringComparison.OrdinalIgnoreCase)).ToList();
            var valid = await core.AdminUsers.Where(u => u.Role != AdminRole.Proctor).Select(u => u.Username).ToListAsync();
            var unknown = wanted.Where(w => !valid.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
            if (unknown.Count > 0) return Bad("unknown_user", $"ไม่พบครู: {string.Join(", ", unknown)}");

            set.SharedWith = wanted.Select(w => valid.First(v => v.Equals(w, StringComparison.OrdinalIgnoreCase))).ToList();
            set.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { set.Id, sharedWith = set.SharedWith });
        });

        g.MapDelete("/sets/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(id);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!IsOwnerOrAdmin(admin!, set)) return Forbid("เฉพาะเจ้าของชุดสอบหรือ Admin ลบได้");
            if (await db.ExamRounds.AnyAsync(r => r.SetId == id))
                return Conflict("set_has_rounds", "ชุดสอบนี้เคยเปิดรอบสอบแล้ว ลบไม่ได้ (เก็บไว้เพื่อผลสอบ)");

            db.ExamSetSources.RemoveRange(db.ExamSetSources.Where(s => s.SetId == id));
            db.ExamSets.Remove(set);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        });

        return app;
    }

    // ---------------------------------------------------------------- helpers

    private static bool IsOwnerOrAdmin(AdminUser admin, ExamSet set) =>
        admin.Role == AdminRole.Admin || string.Equals(admin.Username, set.OwnerUsername, StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> QuestionInLiveRoundAsync(ExamDbContext db, int questionId)
    {
        var liveSetIds = await db.ExamRounds.Where(r => r.State != ExamRoundState.Ended).Select(r => r.SetId).Distinct().ToListAsync();
        if (liveSetIds.Count == 0) return false;
        var q = await db.Questions.Where(x => x.Id == questionId).Select(x => new { x.BankId }).FirstOrDefaultAsync();
        if (q is null) return false;
        return await db.ExamSetSources.AnyAsync(s => liveSetIds.Contains(s.SetId)
            && (s.QuestionId == questionId || (s.Kind == ExamSourceKind.Random && s.BankId == q.BankId)));
    }

    /// <summary>ใช้ค่าจาก request กับ question (ตรวจความถูกต้องตามชนิด) คืนข้อความ error หรือ null</summary>
    internal static string? ApplyQuestion(Question q, ExamQuestionRequest req, ExamAssetStore assets)
    {
        if (!Enum.TryParse<QuestionType>(req.Type ?? "Choice", true, out var type) || !Enum.IsDefined(type))
            return "ชนิดโจทย์ไม่ถูกต้อง (Choice, TrueFalse, ShortAnswer, Essay)";
        if (string.IsNullOrWhiteSpace(req.Text)) return "ต้องมีข้อความโจทย์";
        var points = req.Points ?? 1;
        if (points < 0 || points > 1000 || double.IsNaN(points)) return "คะแนนต้องอยู่ระหว่าง 0-1000";

        string? CheckImage(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return assets.Resolve(name) is null ? $"ไม่พบรูป '{name}' (อัปโหลดก่อน)" : null;
        }
        if (CheckImage(req.Image) is { } imgErr) return imgErr;

        var options = new List<QuestionOption>();
        var correct = new List<int>();
        var accepted = new List<string>();
        bool? tf = null;
        var multi = false;

        switch (type)
        {
            case QuestionType.Choice:
            {
                var raw = req.Options ?? new();
                if (raw.Count < 2 || raw.Count > 10) return "ปรนัยต้องมีตัวเลือก 2-10 ข้อ";
                var ids = raw.Select(o => o.Id ?? 0).ToList();
                var useGiven = ids.All(i => i > 0) && ids.Distinct().Count() == ids.Count;
                for (var i = 0; i < raw.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(raw[i].Text) && string.IsNullOrWhiteSpace(raw[i].Image))
                        return $"ตัวเลือกที่ {i + 1} ว่าง";
                    if (CheckImage(raw[i].Image) is { } e) return e;
                    options.Add(new QuestionOption
                    {
                        Id = useGiven ? ids[i] : i + 1,
                        Text = raw[i].Text?.Trim() ?? string.Empty,
                        Image = string.IsNullOrWhiteSpace(raw[i].Image) ? null : raw[i].Image
                    });
                }
                correct = (req.CorrectOptionIds ?? new()).Distinct().ToList();
                if (correct.Count == 0) return "ต้องระบุเฉลยอย่างน้อย 1 ตัวเลือก";
                if (correct.Any(c => options.All(o => o.Id != c))) return "เฉลยไม่ตรงกับตัวเลือก";
                multi = req.MultiSelect ?? correct.Count > 1;
                if (!multi && correct.Count > 1) return "ปรนัยตัวเลือกเดียวมีเฉลยได้ 1 ข้อ (หรือเปิดโหมดเลือกหลายตัว)";
                break;
            }
            case QuestionType.TrueFalse:
                if (req.TrueFalseAnswer is null) return "ต้องระบุเฉลยถูก/ผิด";
                tf = req.TrueFalseAnswer;
                break;
            case QuestionType.ShortAnswer:
                accepted = (req.AcceptedAnswers ?? new()).Select(a => a?.Trim() ?? "").Where(a => a.Length > 0).Distinct().ToList();
                if (accepted.Count == 0) return "เติมคำต้องมีคำตอบที่ยอมรับอย่างน้อย 1 คำ";
                break;
        }

        q.Type = type;
        q.Category = string.IsNullOrWhiteSpace(req.Category) ? null : req.Category.Trim();
        q.Text = req.Text.Trim();
        q.Image = string.IsNullOrWhiteSpace(req.Image) ? null : req.Image;
        q.Points = points;
        q.MultiSelect = multi;
        q.Options = options;
        q.CorrectOptionIds = correct;
        q.TrueFalseAnswer = tf;
        q.AcceptedAnswers = accepted;
        q.Explanation = string.IsNullOrWhiteSpace(req.Explanation) ? null : req.Explanation.Trim();
        return null;
    }

    private static string? ApplySet(ExamSet set, ExamSetRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title)) return "ต้องตั้งชื่อชุดสอบ";
        var duration = req.DurationMinutes ?? set.DurationMinutes;
        if (duration < 1 || duration > 600) return "เวลาสอบต้องอยู่ระหว่าง 1-600 นาที";
        var identity = set.IdentityMode;
        if (req.IdentityMode is not null && !Enum.TryParse(req.IdentityMode, true, out identity)) return "โหมดตัวตนไม่ถูกต้อง (RequireLogin, GuestWithInfo, GuestAnonymous)";
        var vis = set.ScoreVisibility;
        if (req.ScoreVisibility is not null && !Enum.TryParse(req.ScoreVisibility, true, out vis)) return "การเห็นคะแนนไม่ถูกต้อง (Immediate, Hidden, AfterRelease)";
        if (!Enum.IsDefined(identity) || !Enum.IsDefined(vis)) return "ค่า enum ไม่ถูกต้อง";

        static List<string> Clean(IEnumerable<string>? xs) => (xs ?? Enumerable.Empty<string>())
            .Select(x => x?.Trim() ?? "").Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var folder = req.CollectFolder?.Trim();

        set.Title = req.Title.Trim();
        set.Description = req.Description?.Trim();
        set.DurationMinutes = duration;
        set.IdentityMode = identity;
        set.ScoreVisibility = vis;
        set.ShuffleQuestions = req.ShuffleQuestions ?? set.ShuffleQuestions;
        set.ShuffleOptions = req.ShuffleOptions ?? set.ShuffleOptions;
        set.NoBacktrack = req.NoBacktrack ?? set.NoBacktrack;
        // ผู้ใช้ตัดสิน 11 พ.ย.: พักการเก็บไฟล์อัตโนมัติตอนหมดเวลา (ตัวเลือก ข.) - บังคับปิดเสมอ ExamAutoCollect จึงไม่ทำงาน
        // จะเปิดใหม่ต่อเมื่อ Agent เก็บทั้งโฟลเดอร์เองได้ (ไม่ต้องให้นักเรียนเลือกไฟล์ใน Tray)
        set.CollectFilesOnEnd = false;
        set.ProctorCanSeeResults = req.ProctorCanSeeResults ?? set.ProctorCanSeeResults;
        set.ShowLogo = req.ShowLogo ?? set.ShowLogo;
        // P2-E7: null = ไม่แตะ · "" = กลับค่าเริ่มต้น · ไม่งั้นต้องเป็น #RRGGBB
        if (req.HeaderColor is not null)
        {
            var hc = req.HeaderColor.Trim();
            if (hc.Length == 0) set.HeaderColor = null;
            else if (System.Text.RegularExpressions.Regex.IsMatch(hc, "^#[0-9a-fA-F]{6}$")) set.HeaderColor = hc.ToUpperInvariant();
            else return "สีแถบหัวต้องเป็นรหัส #RRGGBB";
        }
        set.CollectFolder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        set.CollectPattern = string.IsNullOrWhiteSpace(req.CollectPattern) ? null : req.CollectPattern.Trim();
        set.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    private sealed record BuiltSources(List<ExamSetSource> Items, string? Error, IResult? Fail);

    private static async Task<BuiltSources> BuildSourcesAsync(ExamDbContext db, AdminUser admin,
        List<ExamSourceRequest> reqs, List<ExamSetSource> existing)
    {
        var items = new List<ExamSetSource>();
        var order = 0;
        foreach (var r in reqs)
        {
            if (!Enum.TryParse<ExamSourceKind>(r.Kind ?? "", true, out var kind) || !Enum.IsDefined(kind))
                return new(items, "ชนิดแหล่งโจทย์ไม่ถูกต้อง (Fixed, Random)", null);

            var bank = await db.QuestionBanks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == r.BankId);
            if (bank is null) return new(items, $"ไม่พบคลังโจทย์ id {r.BankId}", null);

            var category = string.IsNullOrWhiteSpace(r.Category) ? null : r.Category.Trim();
            var alreadyThere = existing.Any(e => e.Kind == kind && e.BankId == r.BankId && e.QuestionId == r.QuestionId);
            if (!ExamLogic.CanAccessBank(admin, bank) && !alreadyThere)
                return new(items, "", Forbid($"ไม่มีสิทธิ์ใช้คลัง '{bank.Name}'"));

            if (kind == ExamSourceKind.Fixed)
            {
                if (r.QuestionId is null || !await db.Questions.AnyAsync(q => q.Id == r.QuestionId && q.BankId == r.BankId))
                    return new(items, $"ไม่พบโจทย์ id {r.QuestionId} ในคลัง '{bank.Name}'", null);
                items.Add(new ExamSetSource { Kind = kind, BankId = r.BankId, QuestionId = r.QuestionId, SortOrder = order++ });
            }
            else
            {
                var pick = r.PickCount ?? 0;
                if (pick < 1) return new(items, "ต้องระบุจำนวนข้อที่สุ่ม (≥ 1)", null);
                var pool = await db.Questions.CountAsync(q => q.BankId == r.BankId && (category == null || q.Category == category));
                if (pick > pool) return new(items, $"คลัง '{bank.Name}'{(category is null ? "" : $" หมวด '{category}'")} มีโจทย์ {pool} ข้อ สุ่ม {pick} ข้อไม่ได้", null);
                items.Add(new ExamSetSource { Kind = kind, BankId = r.BankId, Category = category, PickCount = pick, SortOrder = order++ });
            }
        }
        return new(items, null, null);
    }

    internal static object ToTeacherView(Question q) => new
    {
        q.Id, q.BankId, q.Category, type = q.Type.ToString(), q.Text, q.Image, q.Points, q.MultiSelect,
        options = q.Options.Select(o => new { o.Id, o.Text, o.Image }),
        q.CorrectOptionIds, q.TrueFalseAnswer, q.AcceptedAnswers, q.Explanation, q.SortOrder, q.CreatedAt, q.UpdatedAt
    };

    private static object ToSetDetail(ExamSet s, AdminUser viewer) => new
    {
        s.Id, s.Title, s.Description, s.OwnerUsername, s.SharedWith, s.DurationMinutes,
        identityMode = s.IdentityMode.ToString(), scoreVisibility = s.ScoreVisibility.ToString(),
        s.ShuffleQuestions, s.ShuffleOptions, s.NoBacktrack,
        s.CollectFilesOnEnd, s.CollectFolder, s.CollectPattern, s.ProctorCanSeeResults, s.CreatedAt, s.UpdatedAt,
        s.ShowLogo, s.HeaderColor, hasLogo = s.LogoData is { Length: > 0 },
        isOwner = IsOwnerOrAdmin(viewer, s)
    };

    private static object ToSetSummary(ExamSet s, List<ExamSetSource> sources, AdminUser viewer) => new
    {
        s.Id, s.Title, s.OwnerUsername, s.SharedWith, s.DurationMinutes,
        identityMode = s.IdentityMode.ToString(), scoreVisibility = s.ScoreVisibility.ToString(),
        s.ShuffleQuestions, s.ShuffleOptions, s.NoBacktrack, s.ProctorCanSeeResults, s.ShowLogo, s.HeaderColor, hasLogo = s.LogoContentType != null,
        fixedQuestionCount = sources.Count(x => x.Kind == ExamSourceKind.Fixed),
        randomPickTotal = sources.Where(x => x.Kind == ExamSourceKind.Random).Sum(x => x.PickCount ?? 0),
        s.UpdatedAt, isOwner = IsOwnerOrAdmin(viewer, s)
    };
}
