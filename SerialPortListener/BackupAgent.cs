using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SerialPortListener
{
    // ตัวสำรองข้อมูลเบื้องหลัง : โปรแกรมเปิดให้ตอนเริ่ม แล้วทำงานต่อแม้ปิดโปรแกรม มีได้ตัวเดียว
    // รันจากสำเนาใน AppData ไม่ล็อกไฟล์โปรแกรม จึงอัปเดต / build ทับได้
    public static class BackupAgent
    {
        public const string Argument = "/backup";
        private const int CheckEverySeconds = 30;
        private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private static readonly string AgentName = "SLCBackup_" + Application.ProductName;
        private static readonly string CopyPath = Path.Combine(Utils.AppDataDir, "backup", "SLCBackup.exe");
        private static readonly string LogPath = Path.Combine(Utils.AppDataDir, "backup_auto.log");

        // เรียกตอนเปิดโปรแกรม ; ตัวที่ทำงานอยู่เป็นรุ่นเก่าให้หยุดแล้วเปิดรุ่นใหม่แทน
        public static void Start()
        {
            // เปิดโปรแกรมพร้อมกันหลายหน้าต่าง : ทำทีละตัว ไม่คัดลอกไฟล์ชนกัน
            using (var starting = new Mutex(false, @"Local\" + AgentName + "_start"))
            {
                try { starting.WaitOne(); }
                catch (AbandonedMutexException) { } // ตัวก่อนหน้าถูกปิดกลางคัน : ได้สิทธิ์แล้ว
                try { StartOne(); }
                finally { starting.ReleaseMutex(); }
            }
        }

        private static void StartOne()
        {
            try
            {
                string program = Application.ExecutablePath;
                string arguments = Argument + " \"" + program + "\"";
                StartWithWindows("\"" + CopyPath + "\" " + arguments);
                bool sameVersion = IsSameFile(program, CopyPath);
                if (IsRunning())
                {
                    if (sameVersion || !Stop())
                        return;
                }
                if (!sameVersion)
                    CopyProgram(program);

                Process.Start(new ProcessStartInfo(CopyPath, arguments)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(CopyPath),
                }).Dispose();
            }
            catch (Exception ex)
            {
                Log("เปิดตัวสำรองข้อมูลไม่สำเร็จ: " + ex.Message);
            }
        }

        // โปรเซสเบื้องหลัง : ทำงานจนถูกสั่งหยุด หรือโปรแกรมถูกถอนการติดตั้ง
        public static void Run(string program)
        {
            bool first;
            using (new Mutex(true, @"Local\" + AgentName, out first))
            using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + AgentName + "_stop"))
            {
                if (!first)
                    return;
                stop.Reset();
                while (File.Exists(program))
                {
                    Check();
                    if (stop.WaitOne(TimeSpan.FromSeconds(CheckEverySeconds)))
                        return;
                }
                StartWithWindows(null);
            }
        }

        // รายการเริ่มต้นของ Windows (Startup) ของผู้ใช้นี้ ; null = เอาออก
        // ผู้ใช้ปิดรายการนี้ใน Task Manager ได้ Windows จำแยกไว้ เปิดโปรแกรมใหม่ไม่ไปเปิดกลับ
        private static void StartWithWindows(string command)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupKey))
                {
                    if (command == null)
                        key.DeleteValue(AgentName, false);
                    else if (command != key.GetValue(AgentName) as string)
                        key.SetValue(AgentName, command);
                }
            }
            catch (Exception ex)
            {
                Log("ตั้งให้เริ่มพร้อม Windows ไม่สำเร็จ: " + ex.Message);
            }
        }

        private static void Check()
        {
            try
            {
                BackupConfig config = BackupConfig.Load();
                BackupStatus status = BackupStatus.Load();
                if (!config.Enabled || !BackupSchedule.IsDue(DateTime.Now, config.StartHour, config.EndHour,
                                                             status.LastSuccess, status.LastError))
                    return;
                try
                {
                    BackupJob.RunAsync(config, Log).GetAwaiter().GetResult();
                    Log("===== Backup Success =====");
                }
                catch (Exception ex)
                {
                    Log("XXXXX Backup Failed XXXXX " + ex.Message);
                    status.LastError = DateTime.Now;
                    status.Error = ex.Message;
                    status.Save();
                }
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Message); // อ่าน / เขียนไฟล์ตั้งค่าไม่ได้ชั่วคราว : ลองใหม่รอบหน้า
            }
        }

        // ข้อความเตือนตอนเปิดโปรแกรม ; ปกติ = null
        public static string Warning()
        {
            BackupStatus status = BackupStatus.Load();
            if (status.LastError == null || !BackupConfig.Load().Enabled ||
                status.LastSuccess > DateTime.Now.AddDays(-1))
                return null;
            return "สำรองข้อมูลอัตโนมัติไม่สำเร็จ\r\n\r\n" +
                "สำเร็จครั้งล่าสุด : " + (status.LastSuccess == null ? "ยังไม่เคย" : status.LastSuccess.Value.ToString("dd/MM/yyyy HH:mm")) +
                "\r\nสาเหตุ : " + status.Error + "\r\n\r\nกรุณาแจ้งผู้ดูแลระบบ (การชั่งยังใช้งานได้ตามปกติ)";
        }

        private static bool IsRunning()
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(@"Local\" + AgentName, out mutex))
                return false;
            mutex.Dispose();
            return true;
        }

        // กำลังสำรองอยู่ = รอให้เสร็จก่อน ; ไม่หยุดในเวลาที่รอ = ใช้ตัวเดิมไปก่อน
        private static bool Stop()
        {
            EventWaitHandle stop;
            if (EventWaitHandle.TryOpenExisting(@"Local\" + AgentName + "_stop", out stop))
                using (stop)
                    stop.Set();
            for (int i = 0; i < 120 && IsRunning(); i++)
                Thread.Sleep(500);
            return !IsRunning();
        }

        private static bool IsSameFile(string a, string b)
        {
            var x = new FileInfo(a);
            var y = new FileInfo(b);
            return y.Exists && x.Length == y.Length && x.LastWriteTimeUtc == y.LastWriteTimeUtc;
        }

        private static void CopyProgram(string program)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CopyPath));
            for (int i = 0; ; i++)
            {
                try
                {
                    File.Copy(program, CopyPath, true);
                    return;
                }
                catch (IOException) when (i < 10)
                {
                    Thread.Sleep(500); // ตัวเก่าเพิ่งหยุด ไฟล์ยังไม่ถูกปล่อย
                }
            }
        }

        private static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Utils.AppDataDir);
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\r\n");
            }
            catch (Exception)
            {
                // เขียน log ไม่ได้ ต้องไม่ทำให้การสำรองล้มเหลว
            }
        }
    }
}
