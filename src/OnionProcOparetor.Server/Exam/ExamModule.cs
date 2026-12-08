using OnionProcOparetor.Server.Endpoints;

namespace OnionProcOparetor.Server.Exam;

/// <summary>จุดลงทะเบียนเดียวของโมดูล Exam (M1-1) - Program.cs เรียกแค่ AddExamModule() กับ MapExamEndpoints()</summary>
public static class ExamModule
{
    public static IServiceCollection AddExamModule(this IServiceCollection services)
    {
        services.AddSingleton<ExamAssetStore>();
        services.AddSingleton<ExamNotifier>();
        services.AddHostedService<ExamRoundWorker>();
        return services;
    }

    public static WebApplication MapExamEndpoints(this WebApplication app)
    {
        app.MapExamAuthoringEndpoints(); // คลังโจทย์/โจทย์/รูป/นำเข้า CSV/ชุดสอบ
        app.MapExamRoundEndpoints();     // รอบสอบ/คุมสอบสด/ตรวจ/ส่งออก + /api/exam-control (จบ/เอาเครื่องออก)
        app.MapExamAgentEndpoints();     // ฝั่ง Agent / Exam Shell
        app.MapExamSettingsEndpoints();  // P2-E6: รายการโปรแกรมต้องห้าม
        return app;
    }
}
