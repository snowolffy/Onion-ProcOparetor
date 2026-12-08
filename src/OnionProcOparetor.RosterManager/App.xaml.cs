using System.Windows;
using OnionProcOparetor.RosterManager.Services;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.RosterManager;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var fileVersion = System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion;
        RosterDiagnostics.WriteLine($"=== Roster Manager เริ่มทำงาน === FileVersion: {fileVersion}, ProcessPath: {Environment.ProcessPath}, PID: {Environment.ProcessId}");

        // ส่ง Theme/Accent.Light.xaml, Theme/Accent.Dark.xaml ของตัวเอง (สีฟ้า #2A6FD6) แทนสีส้ม
        // default ของไลบรารี - URI สัมพัทธ์เพราะไฟล์ยังอยู่ในแอสเซมบลีนี้เอง (WP UI-1a, 2026-11-03)
        ThemeService.Initialize(
            loadSavedTheme: () => SettingsService.Current.Theme,
            saveTheme: theme =>
            {
                var settings = SettingsService.Current;
                settings.Theme = theme.ToString();
                var (success, error) = SettingsService.Save(settings);
                if (!success)
                {
                    RosterDiagnostics.WriteLine($"ThemeService: บันทึกธีมลง settings ไม่สำเร็จ ({error}) - ธีมยังเปลี่ยนแล้วในรอบนี้");
                }
            },
            log: RosterDiagnostics.WriteLine,
            accentLightUri: "/Theme/Accent.Light.xaml",
            accentDarkUri: "/Theme/Accent.Dark.xaml");

        // global handler กัน exception ที่หลุดจาก event handler ไหนก็ตามทำให้ทั้ง process ตาย -
        // pattern เดียวกับ Console/App.xaml.cs (บั๊กจริงที่เคยเจอ: async void event handler ไม่มี
        // try/catch ทำให้ทั้งแอปหายไปเงียบๆ)
        DispatcherUnhandledException += (_, args) =>
        {
            RosterDiagnostics.WriteLine(
                $"UNHANDLED EXCEPTION: {args.Exception.GetType().FullName}: {args.Exception.Message}\n{args.Exception.StackTrace}");

            MessageBox.Show(
                $"เกิดข้อผิดพลาดที่ไม่คาดคิด:\n\n{args.Exception.Message}\n\nรายละเอียดเต็มถูกบันทึกไว้ที่:\n{RosterDiagnostics.LogPath}",
                "เกิดข้อผิดพลาด", MessageBoxButton.OK, MessageBoxImage.Error);

            args.Handled = true;
        };

#if DEBUG
        // เครื่องมือจับภาพตรวจ UI เท่านั้น (WP3-2) - pattern เดียวกับ Console/App.xaml.cs's --dialog=/
        // --shot=/--theme= แต่เล็กกว่ามาก (ไม่มี catalog หน้าต่างย่อยครบทุกตัวแบบ Console) มีเฉพาะ
        // --theme=light|dark (สลับโดยไม่บันทึกลง roster-settings.json), --window=login|roster
        // (เลือกหน้าที่จะถ่าย) และสำหรับ roster ต้องมี --server=host:port --user=... --pass=...
        // (ล็อกอินกับ Server ทดสอบจริงก่อนเปิดหน้า - ไม่มี preview mode ปลอมข้อมูลแบบ Console เพราะ
        // Roster Manager ไม่มี PreviewMode property ใน RosterWindow) ไม่มีใน build Release เพราะ
        // publish-all.ps1 publish ด้วย -c Release เสมอ
        var themeArg = e.Args.FirstOrDefault(a => a.StartsWith("--theme=", StringComparison.Ordinal));
        if (themeArg is not null &&
            Enum.TryParse<AppTheme>(themeArg["--theme=".Length..], ignoreCase: true, out var forcedTheme))
        {
            ThemeService.Set(forcedTheme);
        }

        var windowArg = e.Args.FirstOrDefault(a => a.StartsWith("--window=", StringComparison.Ordinal));
        var shotArg = e.Args.FirstOrDefault(a => a.StartsWith("--shot=", StringComparison.Ordinal));
        if (windowArg is not null && shotArg is not null)
        {
            _ = RunCaptureAsync(windowArg["--window=".Length..], shotArg["--shot=".Length..], e.Args);
            return;
        }
#endif
    }

#if DEBUG
    private async Task RunCaptureAsync(string windowName, string shotPath, string[] args)
    {
        Window window;
        Func<Task>? captureSetup = null;

        if (windowName == "login")
        {
            window = new LoginWindow();
        }
        else if (windowName == "roster")
        {
            var server = Arg(args, "--server=") ?? "localhost:18787";
            var user = Arg(args, "--user=") ?? "Administrator";
            var pass = Arg(args, "--pass=") ?? "";

            var api = new Services.ApiClient();
            api.SetServer(server, useHttps: false);
            var (success, message) = await api.LoginAsync(user, pass);
            if (!success)
            {
                RosterDiagnostics.WriteLine($"--window=roster: login ไม่สำเร็จ ({message}) - ถ่ายภาพไม่ได้");
                Shutdown(3);
                return;
            }

            window = new RosterWindow(api);
        }
        else if (windowName is "add" or "edit" or "pw")
        {
            // P2-R2a: หน้าต่างย่อยที่ต้องใช้ข้อมูลจริงจาก Server ทดสอบ (r8 เพิ่ม/แก้, r14 เปลี่ยนรหัสผ่านของฉัน)
            var api = new Services.ApiClient();
            api.SetServer(Arg(args, "--server=") ?? "localhost:18787", useHttps: false);
            var (success, message) = await api.LoginAsync(Arg(args, "--user=") ?? "Administrator", Arg(args, "--pass=") ?? "");
            if (!success)
            {
                RosterDiagnostics.WriteLine($"--window={windowName}: login ไม่สำเร็จ ({message})");
                Shutdown(3);
                return;
            }

            var students = await api.GetStudentsAsync();
            window = windowName switch
            {
                "add" => new AddEditStudentWindow(api, null, students, Arg(args, "--class=")),
                "edit" => new AddEditStudentWindow(api, students.First(s => s.StudentCode == Arg(args, "--select=")), students),
                _ => new ChangeMyPasswordWindow(api, forced: false)
            };
            if (Arg(args, "--type=") is { } typed && window is AddEditStudentWindow add)
            {
                add.StudentCodeBox.Text = typed; // ทดสอบเช็ครหัสซ้ำทันที
            }
        }
        else if (windowName == "reset")
        {
            var slips = new[] { ("65101", "สมชาย ใจดี", "482913"), ("65102", "สมหญิง รักเรียน", "705266"), ("65104", "กนกพร ศรีสุข", "391840"),
                                ("65105", "ธนากร แก้วมณี", "126557"), ("65106", "พิมพ์ชนก ทองดี", "958302") }
                .Select(t => new Models.PasswordSlipDto { StudentCode = t.Item1, FullName = t.Item2, ClassName = "ม.1/1", Password = t.Item3 }).ToList();
            window = new ResetResultWindow("รีเซ็ตรหัสแล้ว 5 คน", slips);
        }
        else if (windowName == "import")
        {
            // P2-E5: ถ่ายภาพหน้านำเข้า (ขั้น 2) จากไฟล์ --file=<.xlsx/.csv> กับ Server ทดสอบจริง
            var server = Arg(args, "--server=") ?? "localhost:18787";
            var api = new Services.ApiClient();
            api.SetServer(server, useHttps: false);
            var (success, message) = await api.LoginAsync(Arg(args, "--user=") ?? "Administrator", Arg(args, "--pass=") ?? "");
            if (!success)
            {
                RosterDiagnostics.WriteLine($"--window=import: login ไม่สำเร็จ ({message})");
                Shutdown(3);
                return;
            }

            var wizard = new ImportWizardWindow(api);
            // P2-R2b: --step=2|3 · --filter=all|new|update|skip|error · --birth=1 (โหมดวันเกิด) ·
            // --action=importonly|importprint (+ --dump=<json> เขียนใบรหัสที่ได้) = ทดสอบปุ่มนำเข้าจริงโดยไม่คลิก
            int.TryParse(Arg(args, "--step="), out var step);
            await wizard.DebugLoadAsync(Arg(args, "--file=") ?? "", step == 0 ? 2 : step, Arg(args, "--filter="), Arg(args, "--birth=") == "1");
            var importAction = Arg(args, "--action=");
            if (importAction is "importonly" or "importprint")
            {
                var ok = await wizard.DebugCommitAsync(importAction == "importprint", Arg(args, "--dump="));
                RosterDiagnostics.WriteLine($"--window=import --action={importAction}: {(ok ? "สำเร็จ" : "ล้มเหลว")} (ใบรหัส {wizard.ImportedSlips.Count})");
            }

            window = wizard;
        }
        else if (windowName == "print")
        {
            // P2-R2b: --mode=reissue --server= --user= --pass= --class=<ห้อง> --scope=all|new (ออกใหม่จาก Server ทดสอบจริง) ·
            // --slips=<json> (โหลดใบรหัสจากไฟล์ dump) · ไม่ระบุ = ข้อมูลปลอม 20 ใบ · --zoom=50|100|fitwidth|fitpage · --pages=N (จำนวนใบปลอม)
            // --action=close|pdf  --pdf=<path>  --dump=<json> (ทดสอบปุ่ม ออกรหัสแล้วปิด / บันทึก PDF โดยไม่คลิก)
            PrintSlipsWindow print;
            PrintSlipsWindow.DebugNoConfirmClose = true;
            if (Arg(args, "--mode=") == "reissue")
            {
                var server = Arg(args, "--server=") ?? "localhost:18822";
                var api = new Services.ApiClient();
                api.SetServer(server, useHttps: false);
                var (success, message) = await api.LoginAsync(Arg(args, "--user=") ?? "Administrator", Arg(args, "--pass=") ?? "");
                if (!success)
                {
                    RosterDiagnostics.WriteLine($"--window=print: login ไม่สำเร็จ ({message})");
                    Shutdown(3);
                    return;
                }

                var cls = Arg(args, "--class=");
                var all = (await api.GetStudentsAsync(cls)).Where(s => !s.IsDisabled).ToList();
                var never = all.Where(s => s.LastLoginAt is null).ToList();
                print = PrintSlipsWindow.CreateReissueForCapture(api, all, never, cls is null ? "ทุกห้อง" : $"{cls} ทั้งห้อง", Arg(args, "--scope=") == "all");
            }
            else if (Arg(args, "--slips=") is { } slipsFile)
            {
                var loaded = System.Text.Json.JsonSerializer.Deserialize<List<Models.PasswordSlipDto>>(System.IO.File.ReadAllText(slipsFile)) ?? new();
                print = new PrintSlipsWindow(loaded);
            }
            else
            {
                int.TryParse(Arg(args, "--pages="), out var n);
                var slips = Enumerable.Range(1, n > 0 ? n : 20).Select(i => new Models.PasswordSlipDto
                {
                    StudentCode = $"6{i:00000}", FullName = $"นักเรียน ตัวอย่าง {i}", ClassName = $"ม.1/{(i - 1) / 20 + 1}",
                    SchoolEmail = i % 2 == 0 ? $"s{i}@school.ac.th" : null, Password = $"{i * 48611 % 900000 + 100000}"
                }).ToList();
                print = new PrintSlipsWindow(slips);
            }

            var printAction = Arg(args, "--action=");
            window = print;
            captureSetup = async () =>
            {
                var zoom = Arg(args, "--zoom=");
                if (zoom == "fitwidth") print.DebugFit(false);
                else if (zoom == "fitpage") print.DebugFit(true);
                else if (double.TryParse(zoom, out var pct)) print.DebugSetZoom(pct / 100.0);

                if (printAction is "close" or "pdf")
                {
                    var ok = await print.DebugRunAsync(printAction, Arg(args, "--pdf="), Arg(args, "--dump="));
                    RosterDiagnostics.WriteLine($"--window=print --action={printAction}: {(ok ? "สำเร็จ" : "ล้มเหลว")} (รีเซ็ต {print.ResetCount} คน)");
                }
            };
        }
        else if (windowName == "promote")
        {
            // P2-R2b: --server= --user= --pass= · --apply=1 เลื่อนชั้นจริงโดยไม่ถามยืนยัน · --delgrad=1 ลบผู้จบแทนปิดใช้งาน
            var server = Arg(args, "--server=") ?? "localhost:18822";
            var api = new Services.ApiClient();
            api.SetServer(server, useHttps: false);
            var (success, message) = await api.LoginAsync(Arg(args, "--user=") ?? "Administrator", Arg(args, "--pass=") ?? "");
            if (!success)
            {
                RosterDiagnostics.WriteLine($"--window=promote: login ไม่สำเร็จ ({message})");
                Shutdown(3);
                return;
            }

            var promote = new PromoteWindow(api);
            window = promote;
            captureSetup = async () =>
            {
                await promote.DebugAsync(Arg(args, "--apply=") == "1", Arg(args, "--delgrad=") == "1");
                RosterDiagnostics.WriteLine("--window=promote: " + promote.DebugRowsText());
            };
        }
        else if (windowName == "confirm")
        {
            var w = new ConfirmWindow();
            var danger = Arg(args, "--danger=") == "1";
            w.Shell.Title = danger ? "ปิดใช้งาน 5 คน?" : "รีเซ็ตรหัส ณัฐวุฒิ มั่นคง?";
            w.MessageText.Text = danger ? "ล็อกอินไม่ได้จนกว่าจะเปิดใหม่ · ประวัติอยู่ครบ" : "รหัสเดิมใช้ไม่ได้ทันที · ได้รหัสสุ่มใหม่ แล้วพิมพ์ใบได้";
            w.ConfirmButton.Content = danger ? "ปิดใช้งาน" : "รีเซ็ต";
            if (danger) w.ConfirmButton.SetResourceReference(FrameworkElement.StyleProperty, "ButtonDanger");
            window = w;
        }
        else if (windowName == "move")
        {
            window = TextInputWindow.CreateForPreview(new[] { "ม.1/1", "ม.1/2", "ม.2/1" });
        }
        else
        {
            RosterDiagnostics.WriteLine($"--window: ไม่รู้จักชื่อ '{windowName}' - ปิดโปรแกรม");
            Shutdown(2);
            return;
        }

        // --hold=<โฟลเดอร์>: เปิดหน้าต่างบนจอจริงค้างไว้ให้ทดสอบด้วย input จริง (SendInput) · ขอภาพด้วยการสร้างไฟล์
        // <โฟลเดอร์>\snap.req แล้วแอปจะเขียน snap-N.png (RenderTargetBitmap ในแอป ไม่จับจากเดสก์ท็อป) · ลบ <โฟลเดอร์>\quit.req = ปิด
        var holdDir = Arg(args, "--hold=");
        window.ShowActivated = holdDir is not null;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = holdDir is null ? -32000 : 40;
        window.Top = holdDir is null ? -32000 : 30;
        window.Show();
        if (captureSetup is not null)
        {
            await Task.Delay(600);
            await captureSetup();
        }

        // StartupUri เปิด LoginWindow ให้เองก่อน - ปิดทิ้ง (ไม่ใช่ตัวที่กำลังถ่าย) ไม่ให้ค้างบนจอตอน --hold
        foreach (var stray in Windows.OfType<LoginWindow>().Where(w => !ReferenceEquals(w, window)).ToList()) stray.Close();

        if (window is RosterWindow rosterWindow)
        {
            // --view=locked|mustchange|disabled · --class=ม.1/1 · --select=65103,65104 · --empty=1 (จำลองไม่มีนักเรียน)
            await rosterWindow.DebugApplyAsync(Arg(args, "--view="), Arg(args, "--class="), Arg(args, "--select="), Arg(args, "--empty=") == "1");
        }

        // รอให้ InitialLoadAsync (roster) หรือภาพ hero (login) โหลดเสร็จก่อนถ่าย - ไม่มี event ที่
        // บอกว่า "โหลดเสร็จแล้ว" ตรงๆ ง่ายกว่าคือรอเวลาคงที่ให้พอ (เครื่องมือตรวจ UI เท่านั้น ไม่ใช่โค้ด
        // ที่ใช้งานจริง จึงไม่คุ้มที่จะเพิ่ม event/Task ให้รอตรงจุดเป๊ะ)
        await Task.Delay(1200);
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        void Snap(string path, Window? target = null)
        {
            target ??= window;
            // P2-F2: ขนาดภาพ = client area (root visual) ไม่ใช่ ActualWidth/Height ของ Window ที่รวมกรอบระบบ
            // ไม่งั้นหน้าต่างย่อยมีแถบขาวด้านล่าง/ขวา (artifact ของการจับภาพ ไม่ใช่ของหน้าต่างจริง)
            var clientRoot = System.Windows.Media.VisualTreeHelper.GetChildrenCount(target) > 0
                ? System.Windows.Media.VisualTreeHelper.GetChild(target, 0) as FrameworkElement : null;
            var shotW = (int)(clientRoot is { ActualWidth: > 0 } ? clientRoot.ActualWidth : target.ActualWidth);
            var shotH = (int)(clientRoot is { ActualHeight: > 0 } ? clientRoot.ActualHeight : target.ActualHeight);
            RosterDiagnostics.WriteLine($"CAPTURE-SIZE window={target.ActualWidth:F0}x{target.ActualHeight:F0} client={shotW}x{shotH}");
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                shotW, shotH, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(target);

            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = System.IO.File.Create(path);
            encoder.Save(stream);
        }

        if (holdDir is not null)
        {
            window.Activate();
            var n = 0;
            while (window.IsLoaded && !System.IO.File.Exists(System.IO.Path.Combine(holdDir, "quit.req")))
            {
                var req = System.IO.Path.Combine(holdDir, "snap.req");
                if (System.IO.File.Exists(req))
                {
                    System.IO.File.Delete(req);
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    n++;
                    var wi = 0;
                    foreach (Window w in Windows)
                    {
                        // หน้าต่างหลักเป็น snap-N.png · หน้าต่างย่อยที่เปิดอยู่ (dialog) เป็น snap-N-wK.png
                        Snap(System.IO.Path.Combine(holdDir, wi == 0 ? $"snap-{n}.png" : $"snap-{n}-w{wi}.png"), w);
                        System.IO.File.AppendAllText(System.IO.Path.Combine(holdDir, "windows.txt"),
                            $"snap-{n} w{wi} {w.GetType().Name} L={w.Left} T={w.Top} W={w.ActualWidth} H={w.ActualHeight}{Environment.NewLine}");
                        wi++;
                    }
                }
                await Task.Delay(150);
            }
            Shutdown();
            return;
        }

        Snap(shotPath);
        Shutdown();
    }

    private static string? Arg(string[] args, string prefix) =>
        args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
#endif
}
