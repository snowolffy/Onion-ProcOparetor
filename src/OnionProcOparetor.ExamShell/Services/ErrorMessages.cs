namespace OnionProcOparetor.ExamShell.Services;

/// <summary>ข้อความภาษาไทยของทุก error code ในสัญญา API สอบ (ไม่โชว์ข้อความดิบจาก Server)</summary>
public static class ErrorMessages
{
    public static string For(ApiResult r)
    {
        if (!r.Reachable) return "ติดต่อ Server ไม่ได้ กำลังลองใหม่อัตโนมัติ";
        var byCode = r.Error switch
        {
            "login_required" => "ต้องเข้าสู่ระบบก่อนเข้าสอบ",
            "invalid_credentials" => "รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง",
            "info_required" => "กรุณากรอกชื่อ โรงเรียน และเลขที่นั่งสอบให้ครบทุกช่อง",
            "invalid" => "ข้อมูลไม่ถูกต้อง กรุณาตรวจสอบอีกครั้ง",
            "machine_taken" => "เครื่องนี้มีผู้สอบคนอื่นในรอบนี้แล้ว กรุณาแจ้งครูให้เอาเครื่องออกจากรอบก่อน",
            "student_already_attempted" => "บัญชีนี้สอบในรอบนี้ไปแล้ว (ที่เครื่องอื่น) กรุณาแจ้งครู",
            "not_in_round" => "เครื่องนี้ไม่ได้อยู่ในรอบสอบนี้ กรุณาแจ้งครู",
            "signin_disabled" => "ระบบเข้าสู่ระบบนักเรียนปิดอยู่ ใช้เข้าสอบไม่ได้ กรุณาแจ้งครู",
            "empty_exam" => "ชุดสอบนี้ยังไม่มีโจทย์ กรุณาแจ้งครู",
            "round_not_started" => "ยังไม่เริ่มสอบ กรุณารอครู",
            "time_up" => "หมดเวลาสอบแล้ว",
            "backtrack_forbidden" => "ชุดสอบนี้ห้ามย้อนกลับไปแก้ข้อก่อนหน้า",
            "attempt_finished" => "ส่งข้อสอบไปแล้ว แก้ไขไม่ได้",
            "round_ended" => "ครูจบรอบสอบแล้ว",
            "invalid_answer" => "คำตอบไม่ถูกต้อง บันทึกไม่ได้",
            "module_disabled" => "ระบบสอบปิดอยู่ กรุณาแจ้งครู",
            "invalid_event" => "ส่งเหตุการณ์ไม่ได้",
            "not_found" => "ไม่พบข้อมูลที่ขอ กรุณาแจ้งครู",
            _ => null
        };
        if (byCode is not null) return byCode;

        return r.Status switch
        {
            401 => "Server ไม่รู้จักเครื่องนี้หรือยืนยันตัวไม่ผ่าน กรุณาแจ้งครู",
            403 => "ไม่มีสิทธิ์ทำรายการนี้ กรุณาแจ้งครู",
            404 => "ไม่พบข้อมูลที่ขอ กรุณาแจ้งครู",
            429 => "ส่งคำขอถี่เกินไป กรุณารอสักครู่",
            >= 500 => "Server ขัดข้องชั่วคราว กำลังลองใหม่อัตโนมัติ",
            _ => $"เกิดข้อผิดพลาด (รหัส {r.Status}) กรุณาแจ้งครู"
        };
    }

    /// <summary>true = ลองใหม่ได้ (เน็ต/Server ชั่วคราว) · false = ผิดที่ข้อมูล/สถานะ ลองซ้ำก็ไม่หาย</summary>
    public static bool IsTransient(ApiResult r) =>
        !r.Reachable || r.Status >= 500 || r.Status == 401 || r.Status == 429 || r.Status == 408;
}
