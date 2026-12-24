using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SerialPortListener
{
    // ค่าที่ตั้งไว้ในหน้า Setting : configs_backup.txt (key=value ต่อบรรทัด) ไม่มีไฟล์ใช้ค่า default
    public class BackupConfig
    {
        // Program Files (ที่ติดตั้งโปรแกรม) เขียนไฟล์ไม่ได้ถ้าไม่ใช่ admin จึงเก็บ config/log ไว้ใน AppData ของผู้ใช้แทน
        // Utils.AppDataDir แยกตาม build : Blue กับ Pink ไม่ใช้ไฟล์เดียวกัน
        private static readonly string FilePath = Path.Combine(Utils.AppDataDir, "configs_backup.txt");

        public string PgDumpPath = @"C:\Program Files\PostgreSQL\9.5\bin\pg_dump.exe";
        public string BackupDir = @"D:\backupSqlNew";
        public bool Enabled = true;
        public int StartHour = 9;
        public int EndHour = 17;

        public static BackupConfig Load()
        {
            var config = new BackupConfig();
            if (!File.Exists(FilePath))
                return config;

            foreach (string line in File.ReadAllLines(FilePath))
            {
                int idx = line.IndexOf('=');
                if (idx <= 0)
                    continue;

                string value = line.Substring(idx + 1).Trim();
                bool flag;
                int hour;
                switch (line.Substring(0, idx).Trim())
                {
                    case "PgDumpPath": config.PgDumpPath = value; break;
                    case "BackupDir": config.BackupDir = value; break;
                    case "AutoBackupEnabled": if (bool.TryParse(value, out flag)) config.Enabled = flag; break;
                    case "AutoBackupStartHour": if (int.TryParse(value, out hour)) config.StartHour = Clamp(hour); break;
                    case "AutoBackupEndHour": if (int.TryParse(value, out hour)) config.EndHour = Clamp(hour); break;
                }
            }
            return config;
        }

        public void Save()
        {
            Directory.CreateDirectory(Utils.AppDataDir);
            File.WriteAllLines(FilePath, new[]
            {
                "PgDumpPath=" + PgDumpPath,
                "BackupDir=" + BackupDir,
                "AutoBackupEnabled=" + Enabled,
                "AutoBackupStartHour=" + StartHour,
                "AutoBackupEndHour=" + EndHour,
            });
        }

        private static int Clamp(int hour)
        {
            return Math.Max(0, Math.Min(hour, 23));
        }
    }

    // ผลการสำรองล่าสุด : ตัวสำรองเบื้องหลังเขียน โปรแกรมหลักอ่านมาแสดง
    public class BackupStatus
    {
        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
        private static readonly string FilePath = Path.Combine(Utils.AppDataDir, "backup_status.txt");

        public DateTime? LastSuccess;
        public DateTime? LastError;
        public string Error = "";
        public string Note = ""; // สำเร็จแต่ไม่ครบ เช่น ข้ามข้อมูล weight_log

        public static BackupStatus Load()
        {
            var status = new BackupStatus();
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int idx = line.IndexOf('=');
                        if (idx <= 0)
                            continue;
                        string value = line.Substring(idx + 1);
                        switch (line.Substring(0, idx))
                        {
                            case "LastSuccess": status.LastSuccess = Time(value); break;
                            case "LastError": status.LastError = Time(value); break;
                            case "Error": status.Error = value; break;
                            case "Note": status.Note = value; break;
                        }
                    }
            }
            catch (IOException)
            {
                // อีกโปรเซสกำลังเขียน : รอบหน้าอ่านใหม่
            }
            return status;
        }

        public void Save()
        {
            Directory.CreateDirectory(Utils.AppDataDir);
            File.WriteAllLines(FilePath, new[]
            {
                "LastSuccess=" + Text(LastSuccess),
                "LastError=" + Text(LastError),
                "Error=" + Error.Replace("\r", " ").Replace("\n", " "),
                "Note=" + Note,
            });
        }

        private static string Text(DateTime? time)
        {
            return time == null ? "" : time.Value.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }

        private static DateTime? Time(string text)
        {
            DateTime time;
            return DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)
                ? time : (DateTime?)null;
        }
    }

    // สำรองฐานข้อมูล 1 ครั้งด้วย pg_dump ; ใช้ทั้งปุ่ม Backup และตัวสำรองเบื้องหลัง
    public static class BackupJob
    {
        private const string OdbcDsnName = "PostgreSQLS";
        public const string PartialExtension = ".partial";
        // ข้อมูลไม่สำคัญ : อ่านไม่ได้ (เช่น page เสีย) ต้องไม่ทำให้สำรองทั้งฐานไม่ได้
        private const string OptionalTable = "weight_log";

        // คืน path ของไฟล์ ; ไม่สำเร็จ throw พร้อมสาเหตุ
        // ที่อยู่ฐานอ่านจาก ODBC ตัวเดียวกับที่โปรแกรมใช้ชั่งใหม่ทุกครั้ง : IP เปลี่ยนแก้ที่ ODBC ที่เดียว
        public static async Task<string> RunAsync(BackupConfig config, Action<string> log)
        {
            if (!File.Exists(config.PgDumpPath))
                throw new Exception("ไม่พบไฟล์ " + config.PgDumpPath);
            if (string.IsNullOrWhiteSpace(config.BackupDir))
                throw new Exception("กรุณาระบุ Backup Folder");
            Dsn dsn = Dsn.Find(OdbcDsnName);
            if (dsn == null || string.IsNullOrEmpty(dsn.Host) || string.IsNullOrEmpty(dsn.Database))
                throw new Exception($"ไม่พบการตั้งค่า ODBC DSN \"{OdbcDsnName}\"");

            Directory.CreateDirectory(config.BackupDir);
            string file = Path.Combine(config.BackupDir,
                dsn.Database + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".backup");
            // ไฟล์ที่ยังไม่เสร็จต้องไม่ดูเหมือนไฟล์สำรองที่ใช้ได้
            string partial = file + PartialExtension;
            string note = "";
            try
            {
                log($"Backup {dsn.Database} ({dsn.Host}) -> {file}");
                string lastLine = "";
                bool optionalTableFailed = false;
                Action<string> watch = line =>
                {
                    lastLine = line;
                    if (line.IndexOf("table \"" + OptionalTable + "\" failed", StringComparison.OrdinalIgnoreCase) >= 0)
                        optionalTableFailed = true;
                    log(line);
                };
                int exitCode = await DumpAsync(config.PgDumpPath, dsn, partial, "", watch);
                if (exitCode != 0 && optionalTableFailed)
                {
                    // โครงสร้างตารางยังอยู่ในไฟล์ ขาดแค่ข้อมูลของตารางนี้
                    log($"สำรองตาราง {OptionalTable} ไม่ได้ ลองใหม่โดยข้ามข้อมูลตารางนี้");
                    exitCode = await DumpAsync(config.PgDumpPath, dsn, partial,
                        $"--exclude-table-data=public.{OptionalTable} ", watch);
                    if (exitCode == 0)
                    {
                        file = file.Substring(0, file.Length - ".backup".Length) + $"_no_{OptionalTable}.backup";
                        note = $"ไม่รวมข้อมูล {OptionalTable} เพราะอ่านไม่ได้";
                        log(note);
                    }
                }
                if (exitCode != 0)
                    throw new Exception($"pg_dump ไม่สำเร็จ (exit code {exitCode}) {lastLine}");
                File.Move(partial, file);
            }
            finally
            {
                if (File.Exists(partial))
                    File.Delete(partial);
            }

            BackupStatus status = BackupStatus.Load();
            status.LastSuccess = DateTime.Now;
            status.LastError = null;
            status.Error = "";
            status.Note = note;
            status.Save();
            return file;
        }

        private static async Task<int> DumpAsync(string pgDumpPath, Dsn dsn, string file, string extraArgs, Action<string> log)
        {
            string port = string.IsNullOrEmpty(dsn.Port) ? "5432" : dsn.Port;
            var psi = new ProcessStartInfo
            {
                FileName = pgDumpPath,
                // -w : ไม่ถามรหัสผ่าน ไม่งั้นค้างรอโดยไม่มีหน้าต่าง
                Arguments = $"-w -h {dsn.Host} -p {port} -U {dsn.Username} -F c -b {extraArgs}-f \"{file}\" {dsn.Database}",
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.EnvironmentVariables["PGPASSWORD"] = dsn.Password ?? "";

            using (Process process = Process.Start(psi))
            {
                string line;
                while ((line = await process.StandardError.ReadLineAsync()) != null)
                    if (line != "")
                        log(line);
                await Task.Run(() => process.WaitForExit());
                return process.ExitCode;
            }
        }

        private class Dsn
        {
            public string Host, Port, Database, Username, Password;

            public static Dsn Find(string name)
            {
                string[] roots =
                {
                    $@"SOFTWARE\ODBC\ODBC.INI\{name}",
                    $@"SOFTWARE\WOW6432Node\ODBC\ODBC.INI\{name}",
                };
                foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    foreach (string root in roots)
                        using (RegistryKey key = hive.OpenSubKey(root))
                            if (key != null)
                                return new Dsn
                                {
                                    Host = key.GetValue("Servername")?.ToString(),
                                    Port = key.GetValue("Port")?.ToString(),
                                    Database = key.GetValue("Database")?.ToString(),
                                    Username = key.GetValue("Username")?.ToString() ?? key.GetValue("UID")?.ToString(),
                                    Password = key.GetValue("Password")?.ToString(),
                                };
                return null;
            }
        }
    }
}
