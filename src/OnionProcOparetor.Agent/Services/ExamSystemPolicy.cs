using Microsoft.Win32;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// ปิดตัวเลือกในจอ Ctrl+Alt+Del / Win+L ระหว่างสอบด้วย policy ใน registry (P2-E6, 2026-11-13)
/// Agent (SYSTEM) เขียนเข้า hive ของ "ผู้ใช้ที่ login อยู่" (HKU\&lt;SID&gt;) ตอนเริ่มรอบ แล้วลบเฉพาะที่ตัวเองเขียนตอนจบ:
///   HKU\SID\...\Policies\System    DisableLockWorkstation, DisableTaskMgr, DisableChangePassword = 1
///   HKU\SID\...\Policies\Explorer  NoLogoff = 1
///   HKLM\...\Policies\System       HideFastUserSwitching = 1 (นโยบายนี้เป็นระดับเครื่องเท่านั้น)
///
/// - idempotent: Apply ซ้ำ SID เดิมไม่เขียนซ้ำถ้าค่าถูกอยู่แล้ว · เรียกได้ทุกรอบ scan
/// - เก็บ "ค่าเดิม" ก่อนเขียนไว้ใน memory: ไม่มีมาก่อน = ลบทิ้ง · มีอยู่แล้วค่าอื่น = คืนค่าเดิม · มีอยู่แล้วเป็น 1 อยู่ก่อน = ไม่ใช่ของเรา ไม่แตะ
/// - ค่า marker "OnionExamLockdown"=1 ใน key เดียวกันบอกว่าเราเขียน: ถ้า Agent รีสตาร์ตกลางสอบ (memory หาย)
///   ครั้งถัดไปยังรู้ว่าค่า =1 เหล่านั้นเป็นของเรา และจบรอบแล้วลบให้ได้ (ค่าเดิมที่ถูกทับกู้ไม่ได้ในกรณีนี้ ลบเฉยๆ)
/// - เปลี่ยนผู้ใช้กลางรอบ (SID ต่างจากเดิม) = เก็บของคนเก่า (ถ้า hive ยังอยู่) แล้วเขียนให้คนใหม่
/// - disk freeze ล้างให้เองเมื่อรีบูต (Agent ตายกลางสอบ → รีบูตแล้วหาย)
///
/// root ของ HKU/HKLM ฉีดได้เพื่อเทสต์ด้วย key ทดลองใต้ HKCU (ห้ามเขียน policy จริงของเครื่อง dev)
/// ไม่ส่ง Win+L ฯลฯ ผ่าน hook ได้ (Ctrl+Alt+Del กันด้วย hook ไม่ได้) จึงต้องใช้ policy
/// </summary>
public sealed class ExamSystemPolicy
{
    public const string Marker = "OnionExamLockdown";
    private const string SystemPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string ExplorerPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    private sealed record Entry(bool Machine, string Path, string Name);

    private static readonly Entry[] Entries =
    {
        new(false, SystemPath, "DisableLockWorkstation"),
        new(false, SystemPath, "DisableTaskMgr"),
        new(false, SystemPath, "DisableChangePassword"),
        new(false, ExplorerPath, "NoLogoff"),
        new(true, SystemPath, "HideFastUserSwitching"),
    };

    private readonly RegistryKey _usersRoot;
    private readonly RegistryKey _machineRoot;
    private readonly ILogger? _logger;
    private readonly object _lock = new();

    // ค่าเดิมก่อนเราเขียน (null = ไม่มีมาก่อน) เฉพาะรายการที่เราเป็นเจ้าของ
    private readonly Dictionary<(bool Machine, string Path, string Name), object?> _owned = new();
    private string? _appliedSid;

    public ExamSystemPolicy(ILogger? logger = null, RegistryKey? usersRoot = null, RegistryKey? machineRoot = null)
    {
        _logger = logger;
        _usersRoot = usersRoot ?? Registry.Users;
        _machineRoot = machineRoot ?? Registry.LocalMachine;
    }

    /// <summary>SID ที่เขียน policy ไว้ตอนนี้ (null = ยังไม่ได้ apply)</summary>
    public string? AppliedSid { get { lock (_lock) { return _appliedSid; } } }

    /// <summary>
    /// เขียน policy ให้ user นี้ (userSid = SID ของคนที่ login อยู่ · null = ไม่มีคน → ถอนของเดิมแล้วรอ)
    /// เรียกซ้ำได้เรื่อยๆ ระหว่างรอบสอบ
    /// </summary>
    public void Apply(string? userSid)
    {
        lock (_lock)
        {
            if (_appliedSid is not null && !string.Equals(_appliedSid, userSid, StringComparison.OrdinalIgnoreCase))
            {
                RevertLocked();
            }

            if (string.IsNullOrWhiteSpace(userSid))
            {
                return;
            }

            try
            {
                using var userHive = _usersRoot.OpenSubKey(userSid, writable: true);
                if (userHive is null)
                {
                    _logger?.LogWarning("ล็อก Ctrl+Alt+Del: ไม่พบ hive ของ {Sid} ใน HKU (ยังไม่ load?)", userSid);
                    return;
                }

                // อ่านสถานะ marker ก่อนเขียนอะไร (marker ใช้ร่วมกันทั้ง key ห้ามให้การเขียนรอบนี้ไปปนกับของเดิม)
                // (ตอนมี _owned อยู่แล้ว marker ที่เห็นคือของรอบนี้เอง ไม่ใช่ของ Agent ตัวก่อนหน้า → ไม่นับ)
                var marked = new HashSet<(bool, string)>();
                foreach (var e in Entries.Where(_ => _owned.Count == 0))
                {
                    var root = e.Machine ? _machineRoot : userHive;
                    using var k = root.OpenSubKey(e.Path);
                    if (k?.GetValue(Marker) is int mv && mv == 1) marked.Add((e.Machine, e.Path));
                }

                foreach (var e in Entries)
                {
                    SetOne(e, userHive, marked.Contains((e.Machine, e.Path)));
                }

                _appliedSid = userSid;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "เขียน policy ล็อกเครื่องระหว่างสอบไม่สำเร็จ ({Sid})", userSid);
            }
        }
    }

    /// <summary>ถอนเฉพาะที่เราเขียน (จบรอบ/ยกเลิก/เครื่องออกจากรอบ) · เรียกซ้ำได้ ไม่มีอะไรทำก็ไม่เกิดอะไร</summary>
    public void Revert()
    {
        lock (_lock)
        {
            RevertLocked();
        }
    }

    /// <summary>
    /// ถอนหลัง Agent รีสตาร์ต (memory หาย): ถ้าเจอ marker ของเราใน hive ของ user นี้ ลบค่าที่เป็น 1 + marker ทิ้ง
    /// เรียกตอนไม่มีรอบสอบแล้ว (ปลอดภัยเรียกทุก tick แต่เปิด registry ถูกๆ ครั้งเดียวต่อคำสั่ง)
    /// </summary>
    public void RevertOrphans(string? userSid)
    {
        lock (_lock)
        {
            RevertLocked();
            if (string.IsNullOrWhiteSpace(userSid)) return;
            try
            {
                using var userHive = _usersRoot.OpenSubKey(userSid, writable: true);
                foreach (var e in Entries)
                {
                    var root = e.Machine ? _machineRoot : userHive;
                    if (root is null) continue;
                    using var key = root.OpenSubKey(e.Path, writable: true);
                    if (key is null || key.GetValue(Marker) is not int m || m != 1) continue;
                    if (key.GetValue(e.Name) is int v && v == 1) key.DeleteValue(e.Name, throwOnMissingValue: false);
                    key.DeleteValue(Marker, throwOnMissingValue: false);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "ตรวจ policy ล็อกเครื่องที่ค้างไม่สำเร็จ");
            }
        }
    }

    private void SetOne(Entry e, RegistryKey userHive, bool hasMarker)
    {
        var root = e.Machine ? _machineRoot : userHive;
        using var key = root.CreateSubKey(e.Path, writable: true);
        var current = key.GetValue(e.Name);
        var id = (e.Machine, e.Path, e.Name);

        if (!_owned.ContainsKey(id))
        {
            // 1 อยู่ก่อนและไม่มี marker = ของคนอื่น/baseline ไม่แตะ · มี marker (Agent รีสตาร์ต) = ของเรา กู้ค่าเดิมไม่ได้ → ลบตอนจบ
            var alreadyOne = current is int c && c == 1;
            if (!alreadyOne || hasMarker)
            {
                _owned[id] = alreadyOne ? null : current;
            }
        }

        if (!_owned.ContainsKey(id)) return;

        if (!(current is int cur && cur == 1))
        {
            key.SetValue(e.Name, 1, RegistryValueKind.DWord);
        }

        if (!hasMarker)
        {
            key.SetValue(Marker, 1, RegistryValueKind.DWord);
        }
    }

    private void RevertLocked()
    {
        if (_owned.Count == 0 && _appliedSid is null) return;
        var sid = _appliedSid;
        try
        {
            using var userHive = sid is null ? null : _usersRoot.OpenSubKey(sid, writable: true);
            foreach (var ((machine, path, name), previous) in _owned)
            {
                var root = machine ? _machineRoot : userHive;
                if (root is null) continue; // hive ถูก unload (logoff) = ค่าหายไปกับ hive แล้ว
                using var key = root.OpenSubKey(path, writable: true);
                if (key is null) continue;
                if (previous is null) key.DeleteValue(name, throwOnMissingValue: false);
                else key.SetValue(name, previous);
                key.DeleteValue(Marker, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "ถอน policy ล็อกเครื่องระหว่างสอบไม่สำเร็จ");
        }
        finally
        {
            _owned.Clear();
            _appliedSid = null;
        }
    }
}
