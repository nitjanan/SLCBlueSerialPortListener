using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;

namespace SerialPortListener
{
    /// <summary>
    /// ศูนย์รวมวิธีอ่านค่าน้ำหนักจากพอร์ตอนุกรม
    /// แต่ละสาขาใช้ตาชั่งคนละรุ่น รูปแบบข้อมูลที่ส่งมาจึงไม่เหมือนกัน
    /// เดิมแยกกันอยู่คนละ branch ตอนนี้รวมมาไว้ที่เดียวแล้วให้เลือกจากหน้า ucHelp
    /// เก็บค่าที่เลือกไว้ใน config_serial.txt (รูปแบบเดียวกับ ReportMainTemplate)
    /// </summary>
    public static class SerialDataHandler
    {
        /// <summary>วิธีแยกค่าน้ำหนักออกจากข้อความที่รับมา</summary>
        public enum ParseMode
        {
            /// <summary>ตัดท้ายที่ Terminator แล้วตัดหน้าที่ Start จากนั้นจับตัวเลขด้วย Pattern</summary>
            Delimited,
            /// <summary>จับตัวเลขจากก้อนข้อมูลที่เพิ่งรับมาโดยตรง ไม่สนใจตัวคั่น</summary>
            RawChunk,
            /// <summary>หาจุดเริ่มจาก p หรือ q แล้วตรวจความสมเหตุสมผลของค่าก่อนรับ</summary>
            ValidatedPQ,
            /// <summary>อ่านบรรทัดสมบูรณ์บรรทัดสุดท้ายด้วย regex เต็มรูปแบบ ถอยไปบรรทัดก่อนหน้าถ้าเพี้ยน</summary>
            LineFrame,
            /// <summary>หา marker ในบรรทัด แล้วอ่านฟิลด์ตัวเลขความกว้างคงที่ที่มีทศนิยมแฝง</summary>
            LineMarker,
            /// <summary>หาจุดเริ่มจาก q ตัวสุดท้าย ค่าที่ไม่ลงตัว 10/เกินพิสัยตัดหลักท้ายทิ้งแทนการปัดทิ้งทั้งค่า</summary>
            JobQTruncate
        }

        /// <summary>นิยามของวิธีอ่านหนึ่งแบบ</summary>
        public class HandlerInfo
        {
            public string Key;            // คีย์ที่เก็บลงไฟล์ตั้งค่า
            public string DisplayName;    // ข้อความที่แสดงในคอมโบบ็อกซ์
            public string SourceBranch;   // branch ต้นทาง เอาไว้ไล่ย้อนกลับได้
            public ParseMode Mode;

            public string Terminator;     // ข้อความที่ใช้ตัดท้าย (null = ไม่ตัด)
            public string Start;          // ข้อความที่ใช้ตัดหน้า (null = ไม่ตัด)
            public int StartOffset;       // ข้ามกี่ตัวอักษรหลังจุดเริ่ม
            public string Pattern = @"\d+";

            public int MaxTextLength = 1000;  // ความยาวสูงสุดที่เก็บไว้ในช่องข้อมูลดิบ
            public bool TrimLeadingZeros = true;
            public bool ErrorOnNoMatch;   // อ่านไม่ได้ให้แสดง Error แทนการเงียบ
            public bool NoDataTimeout;    // ไม่มีข้อมูลเข้าภายใน 1.5 วินาที ให้แสดง Error
            public bool AutoWeight;       // ผู้ใช้ที่มีสิทธิ auto_weight ให้ตั้งน้ำหนักเป็น 100 โดยไม่อ่านพอร์ต
            public bool Buffered;         // รับข้อมูลลงบัฟเฟอร์ แล้วให้ timer อัปเดตหน้าจอแทน
            public bool StripParityBit;   // ตัดบิตที่ 8 (parity) ทิ้งก่อนแปลงเป็นข้อความ สำหรับตาชั่ง 7E1 ที่ไดรเวอร์/สาย USB ไม่ตัดให้
                                          // LineFrame: ตัด STX/อักขระควบคุมหัวท้ายบรรทัดก่อนเทียบ FrameRegex ด้วย

            // ใช้เฉพาะ LineFrame / LineMarker
            public string FrameRegex;
            public string Marker;
            public int FieldLength;
            public int DecimalPlaces;
            public int RoundDownStep;     // LineFrame: ปัดค่าลงเป็นขั้นตามนี้ (เช่น 10: 95 -> 90), 0 = ไม่ปัด
        }

        public const string DefaultKey = "KG_CR";

        /// <summary>รายการวิธีอ่านทั้งหมดที่รวบรวมมาจากทุก branch</summary>
        public static readonly HandlerInfo[] Handlers = new HandlerInfo[]
        {
            new HandlerInfo { Key = "KG_CR", DisplayName = "1. KG + CR (มาตรฐาน) [Master]",
                SourceBranch = "Blue_Master / Master_Blue_1", Mode = ParseMode.Delimited,
                Terminator = "KG", Start = "\r" },

            new HandlerInfo { Key = "RAW", DisplayName = "2. อ่านตรงจากข้อมูลดิบ (ไม่มีตัวคั่น) [39]",
                SourceBranch = "39_Blue_new_11/03/25", Mode = ParseMode.RawChunk,
                TrimLeadingZeros = false },

            new HandlerInfo { Key = "KG_LOWER_CR", DisplayName = "3. kg + CR (ตัวพิมพ์เล็ก) [Uni, CTM]",
                SourceBranch = "Blue_Uni_11/03/25, Blue_Uni_Auto_update_01/08/2026, CTM_Blue_11/03/25, CTM_Pink_11/03/25, Pink_Uni_11/03/25, Pink_Uni_Auto_update_01/08/2026",
                Mode = ParseMode.Delimited, Terminator = "kg", Start = "\r" },

            new HandlerInfo { Key = "KG_LOWER_G3", DisplayName = "4. kg + G (เครื่องพี่รุ่ง) [T1]",
                SourceBranch = "Blue_T1_11/03/25, Pink_T1_11/03/25", Mode = ParseMode.Delimited,
                Terminator = "kg", Start = "G", StartOffset = 3 },

            new HandlerInfo { Key = "CR_PAREN3", DisplayName = "5. CR + วงเล็บเปิด [39, T4, TYM_new]",
                SourceBranch = "39_Blue_new_11/03/25, 39_Pink_New_11/03/25, Blue_T4_Auto_update_01/08/2026, Pink_T4_11/03/25, Pink_T4_Auto_update_01/08/2026, TYM_Blue_new_11/03/25",
                Mode = ParseMode.Delimited, Terminator = "\r", Start = "(", StartOffset = 3 },

            new HandlerInfo { Key = "CR_PAREN3_AUTO", DisplayName = "6. CR + วงเล็บเปิด + น้ำหนักอัตโนมัติ [T1_clean]",
                SourceBranch = "Blue_T1_clean", Mode = ParseMode.Delimited,
                Terminator = "\r", Start = "(", StartOffset = 3, AutoWeight = true },

            new HandlerInfo { Key = "CR_P", DisplayName = "7. CR + p [T4_15_11, M3]",
                SourceBranch = "Blue_T4_15_11 / M3&Blue_match", Mode = ParseMode.Delimited,
                Terminator = "\r", Start = "p" },

            new HandlerInfo { Key = "CR_PQ_VALIDATED", DisplayName = "8. CR + p/q พร้อมตรวจค่าผิดปกติ [39_fix_invoid]",
                SourceBranch = "39_Blue_new_fix_invoid", Mode = ParseMode.ValidatedPQ,
                Terminator = "\r", TrimLeadingZeros = false },

            new HandlerInfo { Key = "KN_CR", DisplayName = "9. KN + CR [KT]",
                SourceBranch = "KT_Blue_11/03/25", Mode = ParseMode.Delimited,
                Terminator = "KN", Start = "\r" },

            new HandlerInfo { Key = "NSM", DisplayName = "10. NSM (ST,GS, + ,Kg) [NSM]",
                SourceBranch = "NSM_Blue_11/03/25", Mode = ParseMode.Delimited,
                Terminator = ",Kg", Start = "ST,GS,", MaxTextLength = 50, ErrorOnNoMatch = true },

            new HandlerInfo { Key = "NSM_AUTO", DisplayName = "11. NSM + น้ำหนักอัตโนมัติ + ตัดเมื่อไม่มีข้อมูล [NSM, OLD_NSM]",
                SourceBranch = "NSM_Blue_Auto_update_01/08/2026, OLD_NSM_Blue_Auto_update_01/08/2026", Mode = ParseMode.Delimited,
                Terminator = ",Kg", Start = "ST,GS,", MaxTextLength = 50, ErrorOnNoMatch = true,
                NoDataTimeout = true, AutoWeight = true },

            new HandlerInfo { Key = "NSM_TIMEOUT_NO_AUTO", DisplayName = "12. NSM + ตัดเมื่อไม่มีข้อมูล (ไม่มีน้ำหนักอัตโนมัติ) [NSM_New]",
                SourceBranch = "NSM_Blue_New_11/03/25", Mode = ParseMode.Delimited,
                Terminator = ",Kg", Start = "ST,GS,", MaxTextLength = 50, ErrorOnNoMatch = true,
                NoDataTimeout = true },

            new HandlerInfo { Key = "ETB_P", DisplayName = "13. ETB + p [SURAT]",
                SourceBranch = "FT_ST_SURAT_STP_2025", Mode = ParseMode.Delimited,
                Terminator = "\x17", Start = "p" },

            // ปรับให้ตรงกับ "แบบ q ... ETB [JOB ขาออก]" (JobOutQMarker) ใน STOCK_SLCSerialPortListener:
            // ตัดถึง ETB (\x17) ตัวสุดท้าย เอาเลขหลัง q ตัวสุดท้าย ค่าที่ไม่ลงตัว 10/เกินพิสัยตัดหลักท้ายทิ้งแทนการปัดทิ้งทั้งค่า (ดู ParseJobQ)
            // คีย์เดิมคงไว้ เครื่องที่เลือกข้อนี้อยู่แล้วจะได้ไม่ต้องตั้งค่าใหม่
            // ตาชั่งนี้ส่งข้อมูลถี่มาก ถ้า BeginInvoke ทุกก้อนคิว UI จะล้นจนโปรแกรมค้าง
            // จึงรับแบบบัฟเฟอร์ให้ timer ระบาย และเก็บข้อความไว้แค่ 50 ตัวอักษรเหมือน STOCK
            new HandlerInfo { Key = "JOB_Q_TRUNCATE", DisplayName = "14. JOB ขาออก: q ... ETB + ตัดหลักท้ายเมื่อค่าผิดปกติ [JOB]",
                SourceBranch = "JOB_Blue_Auto_update_01/08/2026, STOCK_SLCSerialPortListener (JobOutQMarker)", Mode = ParseMode.JobQTruncate,
                Terminator = "\x17", Buffered = true, MaxTextLength = 50 },

            // "JOB ขาเข้า" - แบบ CR+วงเล็บเปิดเดิมของ JOB, ถูกคอมเมนต์ปิดใน JOB_Blue_Auto_update_01/08/2026 แล้วสลับไปใช้ JOB_Q_TRUNCATE แทน แต่ยังคงไว้เป็นตัวเลือก
            new HandlerInfo { Key = "CR_PAREN3_JOB", DisplayName = "15. JOB ขาเข้า: CR + วงเล็บเปิด [JOB (comment ปิด)]",
                SourceBranch = "JOB_Blue_11/03/25 (คอมเมนต์ปิดใน JOB_Blue_Auto_update_01/08/2026)", Mode = ParseMode.Delimited,
                Terminator = "\r", Start = "(", StartOffset = 3 },

            // แบบไม่ตัดหน้าที่ STX คงไว้เผื่อเครื่องที่ตั้งเป็นแบบนี้อยู่แล้ว
            // ที่จริงโค้ดใน SRD ใช้ LastIndexOf("\x02") (STX มองไม่เห็นใน editor) ให้ใช้ข้อ 19 แทน
            new HandlerInfo { Key = "STX_SIGNED", DisplayName = "16. CR (รองรับน้ำหนักติดลบ) [SRD]",
                SourceBranch = "SRD_Blue_11/03/25, SRD_Pink_11/03/25", Mode = ParseMode.Delimited,
                Terminator = "\r", Pattern = @"-?\d+", TrimLeadingZeros = false },

            new HandlerInfo { Key = "KRABI_FRAME", DisplayName = "17. อ่านทีละบรรทัดแบบมีสถานะ (กระบี่) [KRABI]",
                SourceBranch = "KRABI_STP_2026", Mode = ParseMode.LineFrame, Buffered = true,
                FrameRegex = @"^\((?<status>[^\r\n])[ \t]*(?<weight>[-+]?\d+)[ \t]+(?<extra>[-+]?\d+)[ \t]*$" },

            new HandlerInfo { Key = "TYM_MARKER", DisplayName = "18. อ่านฟิลด์ความกว้างคงที่หลัง *0 (TYM) [TYM]",
                SourceBranch = "TYM_Blue_Auto_update_01/08/2026", Mode = ParseMode.LineMarker,
                Buffered = true, Marker = "*0", FieldLength = 12, DecimalPlaces = 6 },

            // ตามโค้ดจริงใน SRD_Blue_11/03/25 / SRD_Pink_11/03/25: ตัดท้ายที่ CR ตัวสุดท้าย ตัดหน้าที่ STX (\x02) ตัวสุดท้าย
            // ค่าบวกตัด 0 ด้านหน้า ค่าติดลบคงไว้ตามที่รับมา (TrimStart('0') ไม่แตะ "-00..." ให้ผลเหมือนต้นทาง)
            new HandlerInfo { Key = "STX_CR_SIGNED", DisplayName = "19. STX + CR (รองรับน้ำหนักติดลบ) [SRD]",
                SourceBranch = "SRD_Blue_11/03/25, SRD_Pink_11/03/25", Mode = ParseMode.Delimited,
                Terminator = "\r", Start = "\u0002", Pattern = @"-?\d+", MaxTextLength = 500 },

            // เหมือนข้อ 17 แต่สำหรับตาชั่งกระบี่ที่ส่ง 7 บิต + even parity ผ่านสาย USB-Serial ที่ไม่ตัดบิต parity ให้
            // (ข้อมูลดิบในข้อ 17 จะเห็นเป็น "?(0?????30?????0?") ตัดบิตที่ 8 ทิ้ง และตัด STX/อักขระควบคุมหน้า '(' ออก
            // ใช้ได้ทั้งตั้งพอร์ต 8/None และ 7/Even
            new HandlerInfo { Key = "KRABI_FRAME_7E1", DisplayName = "20. อ่านทีละบรรทัดแบบมีสถานะ (กระบี่) ตัดบิต parity 7E1 [KRABI]",
                SourceBranch = "KRABI_STP_2026", Mode = ParseMode.LineFrame, Buffered = true, StripParityBit = true,
                FrameRegex = @"^\((?<status>[^\r\n])[ \t]*(?<weight>[-+]?\d+)[ \t]+(?<extra>[-+]?\d+)[ \t]*$" },

            // ตาชั่งส่งบรรทัดแบบ " q      084&<TAB>*E" : หลัง q คือฟิลด์น้ำหนักกว้าง 7 ตัวชิดขวา (เติมช่องว่างด้านหน้า)
            // ตามด้วยอักขระอื่นที่อาจเป็นตัวเลขติดกันได้ (เช่น " q     502!<8*" = 50, " q      084&" = 0)
            // จึงต้องตัดที่ 7 ตัวพอดี ห้ามอ่านตัวเลขต่อเนื่อง; ParseLineFrame ตัดช่องว่างและตรวจว่าเป็นตัวเลขล้วนก่อนรับ
            // หน้าจอตาชั่งแสดงขั้นละ 10 แต่ค่าที่ส่งมาละเอียดกว่า (" q     95%2." หน้าจอ = 90) จึงปัดลงเป็นขั้นละ 10
            new HandlerInfo { Key = "Q_FIXED7", DisplayName = "21. q + ฟิลด์น้ำหนักกว้าง 7 ตัวชิดขวา ปัดลงขั้นละ 10 (อ่านทีละบรรทัด)",
                SourceBranch = "-", Mode = ParseMode.LineFrame, Buffered = true, RoundDownStep = 10,
                FrameRegex = @"^[^q\r\n]{0,3}q(?<weight>[ \-0-9]{7})" }
        };

        private static readonly string ConfigPath =
            Path.Combine(Utils.AppDataDir, "config_serial.txt");

        public static string ConfigFilePath
        {
            get { return ConfigPath; }
        }

        public static HandlerInfo Find(string key)
        {
            if (!string.IsNullOrEmpty(key))
                foreach (HandlerInfo h in Handlers)
                    if (string.Equals(h.Key, key, StringComparison.OrdinalIgnoreCase))
                        return h;
            return null;
        }

        // ---- อ่าน/เขียนไฟล์ตั้งค่า config_serial.txt ----
        // ไฟล์เดียวเก็บทั้งวิธีอ่านค่าและพารามิเตอร์ของสายสัญญาณ ในรูปแบบ key=value
        // บรรทัดที่ไม่รู้จักจะถูกคงไว้เสมอ เผื่อมีคนเพิ่มค่าอื่นไว้เอง

        /// <summary>อ่านทั้งไฟล์เป็นคู่ key/value ถ้าไม่มีไฟล์หรืออ่านไม่ได้จะคืนรายการว่าง</summary>
        private static Dictionary<string, string> ReadConfig()
        {
            Dictionary<string, string> d =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(ConfigPath))
                {
                    foreach (string line in File.ReadAllLines(ConfigPath))
                    {
                        string t = line.Trim();
                        if (t.Length == 0 || t.StartsWith("#"))
                            continue;
                        int eq = t.IndexOf('=');
                        if (eq <= 0)
                            continue;
                        d[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
                // อ่านไม่ได้ให้ถือว่ายังไม่เคยตั้งค่า ไม่ต้องทำให้โปรแกรมล้ม
            }
            return d;
        }

        /// <summary>เขียนค่าที่ส่งมาลงไฟล์ โดยคงบรรทัดอื่นและคอมเมนต์เดิมไว้</summary>
        private static bool WriteConfig(Dictionary<string, string> values)
        {
            try
            {
                List<string> lines = new List<string>();
                if (File.Exists(ConfigPath))
                    lines.AddRange(File.ReadAllLines(ConfigPath));

                foreach (KeyValuePair<string, string> kv in values)
                {
                    bool replaced = false;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        string t = lines[i].Trim();
                        if (t.Length == 0 || t.StartsWith("#"))
                            continue;
                        int eq = t.IndexOf('=');
                        if (eq > 0 && t.Substring(0, eq).Trim().Equals(kv.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            lines[i] = kv.Key + "=" + kv.Value;
                            replaced = true;
                            break;
                        }
                    }
                    if (!replaced)
                        lines.Add(kv.Key + "=" + kv.Value);
                }

                if (!Directory.Exists(Utils.AppDataDir))
                    Directory.CreateDirectory(Utils.AppDataDir);
                File.WriteAllLines(ConfigPath, lines.ToArray());
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>อ่านคีย์วิธีอ่านที่เลือกไว้ ถ้าไม่มีหรือไม่รู้จักให้ใช้ค่าเริ่มต้น</summary>
        public static string GetSelectedKey()
        {
            string v;
            if (ReadConfig().TryGetValue("Handler", out v))
            {
                HandlerInfo h = Find(v);
                if (h != null)
                    return h.Key;
            }
            return DefaultKey;
        }

        public static HandlerInfo GetSelectedHandler()
        {
            return Find(GetSelectedKey()) ?? Find(DefaultKey);
        }

        public static bool SaveSelectedHandler(string key)
        {
            if (Find(key) == null)
                return false;
            Dictionary<string, string> d = new Dictionary<string, string>();
            d["Handler"] = key;
            return WriteConfig(d);
        }

        // ---- พารามิเตอร์ของสายสัญญาณ ----
        // ค่าเริ่มต้นตรงกับที่โปรแกรมเคยใช้มาก่อนมีไฟล์ตั้งค่า จะได้ไม่เปลี่ยนพฤติกรรมเดิม

        /// <summary>พารามิเตอร์พอร์ตที่บันทึกไว้ (ไม่รวมชื่อพอร์ต ซึ่งอยู่ที่ config_port.txt)</summary>
        public class PortSettings
        {
            public int BaudRate = 2400;
            public Parity Parity = Parity.None;
            public int DataBits = 7;
            public StopBits StopBits = StopBits.One;
        }

        public static PortSettings GetPortSettings()
        {
            PortSettings ps = new PortSettings();
            Dictionary<string, string> d = ReadConfig();
            string v;

            int baud;
            if (d.TryGetValue("BaudRate", out v) && int.TryParse(v, out baud) && baud > 0)
                ps.BaudRate = baud;

            if (d.TryGetValue("Parity", out v))
            {
                try { ps.Parity = (Parity)Enum.Parse(typeof(Parity), v, true); }
                catch (Exception) { }
            }

            int bits;
            if (d.TryGetValue("DataBits", out v) && int.TryParse(v, out bits) && bits >= 5 && bits <= 8)
                ps.DataBits = bits;

            if (d.TryGetValue("StopBits", out v))
            {
                try { ps.StopBits = (StopBits)Enum.Parse(typeof(StopBits), v, true); }
                catch (Exception) { }
            }
            return ps;
        }

        public static bool SavePortSettings(PortSettings ps)
        {
            if (ps == null)
                return false;
            Dictionary<string, string> d = new Dictionary<string, string>();
            d["BaudRate"] = ps.BaudRate.ToString();
            d["Parity"] = ps.Parity.ToString();
            d["DataBits"] = ps.DataBits.ToString();
            d["StopBits"] = ps.StopBits.ToString();
            return WriteConfig(d);
        }

        /// <summary>ผลลัพธ์จากการพยายามแยกค่าน้ำหนัก</summary>
        public struct ParseResult
        {
            public bool HasValue;   // แยกค่าได้
            public bool IsError;    // แยกไม่ได้ และวิธีนี้กำหนดให้แสดง Error
            public string Text;     // ค่าที่จะเอาไปแสดง
            public bool IsNegative;
        }

        private static readonly char[] LineBreaks = new char[] { '\r', '\n' };
        private static readonly char[] FrameControlChars = new char[] { '\u0000', '\u0002', '\u0003', '\u0004', '\u0017', '\u001C', '\u001D', '\u001E', '\u001F' };

        /// <summary>แปลงไบต์จากพอร์ตเป็นข้อความ ASCII
        /// ใช้กับรูปแบบที่ตั้ง StripParityBit (ข้อ 20) ตาชั่งกระบี่ส่ง 7 บิต + even parity บางสาย USB-Serial ส่งบิต parity มาเป็นบิตที่ 8 ด้วยแม้ตั้ง 7E1 แล้ว
        /// ไบต์ที่มีบิตนี้ (ช่องว่าง, CR, เลข 1/2/4/7/8 ฯลฯ) จะกลายเป็น '?' ทำให้อ่านค่าไม่ได้ จึงตัดบิตนี้ทิ้งก่อน</summary>
        public static string Decode(HandlerInfo h, byte[] data)
        {
            if (data == null || data.Length == 0)
                return string.Empty;
            if (h == null || !h.StripParityBit)
                return Encoding.ASCII.GetString(data);
            char[] chars = new char[data.Length];
            for (int i = 0; i < data.Length; i++)
                chars[i] = (char)(data[i] & 0x7F);
            return new string(chars);
        }

        /// <summary>
        /// แยกค่าน้ำหนัก เป็นฟังก์ชันล้วน ไม่แตะ UI จึงเอาไปทดสอบแยกได้
        /// accumulated = ข้อความสะสมทั้งหมดในช่องข้อมูลดิบ, chunk = ก้อนที่เพิ่งรับเข้ามา
        /// </summary>
        public static ParseResult Parse(HandlerInfo h, string accumulated, string chunk)
        {
            ParseResult r = new ParseResult();
            if (h == null)
                return r;
            try
            {
                switch (h.Mode)
                {
                    case ParseMode.RawChunk:
                        return MatchNumber(h, chunk ?? string.Empty);

                    case ParseMode.ValidatedPQ:
                        return ParseValidatedPQ(h, accumulated);

                    case ParseMode.LineFrame:
                        return ParseLineFrame(h, accumulated);

                    case ParseMode.LineMarker:
                        return ParseLineMarker(h, accumulated);

                    case ParseMode.JobQTruncate:
                        return ParseJobQ(h, accumulated);

                    default:
                        return ParseDelimited(h, accumulated);
                }
            }
            catch (Exception)
            {
                // ข้อมูลยังมาไม่ครบเป็นเรื่องปกติ ให้ถือว่ายังอ่านไม่ได้
                r.IsError = h.ErrorOnNoMatch;
                return r;
            }
        }

        private static ParseResult ParseDelimited(HandlerInfo h, string text)
        {
            ParseResult r = new ParseResult();
            if (string.IsNullOrEmpty(text))
            {
                r.IsError = h.ErrorOnNoMatch;
                return r;
            }

            string window = text;
            if (!string.IsNullOrEmpty(h.Terminator))
            {
                int end = window.LastIndexOf(h.Terminator, StringComparison.Ordinal);
                if (end < 0)
                {
                    r.IsError = h.ErrorOnNoMatch;
                    return r;
                }
                window = window.Remove(end);
            }
            if (!string.IsNullOrEmpty(h.Start))
            {
                int start = window.LastIndexOf(h.Start, StringComparison.Ordinal);
                if (start < 0)
                {
                    r.IsError = h.ErrorOnNoMatch;
                    return r;
                }
                start += h.StartOffset;
                if (start > window.Length)
                {
                    r.IsError = h.ErrorOnNoMatch;
                    return r;
                }
                window = window.Substring(start);
            }
            return MatchNumber(h, window);
        }

        private static ParseResult MatchNumber(HandlerInfo h, string window)
        {
            ParseResult r = new ParseResult();
            MatchCollection mc = Regex.Matches(window, h.Pattern);
            if (mc.Count == 0)
            {
                r.IsError = h.ErrorOnNoMatch;
                return r;
            }
            string v = mc[0].Value;
            r.IsNegative = v.StartsWith("-");
            r.Text = h.TrimLeadingZeros ? v.TrimStart('0').PadLeft(1, '0') : v;
            r.HasValue = true;
            return r;
        }

        // 39_Blue_new_fix_invoid: หาจุดเริ่มจาก p หรือ q ตัวสุดท้าย แล้วกรองค่าที่เป็นไปไม่ได้ทิ้ง
        private static ParseResult ParseValidatedPQ(HandlerInfo h, string text)
        {
            ParseResult r = new ParseResult();
            if (string.IsNullOrEmpty(text))
                return r;

            int end = text.LastIndexOf('\r');
            if (end < 0)
                return r;
            string window = text.Remove(end);

            int op = window.LastIndexOfAny(new char[] { 'p', 'q' });
            if (op < 0)
                return r;
            window = window.Substring(op);

            MatchCollection mc = Regex.Matches(window, h.Pattern);
            if (mc.Count == 0)
                return r;

            int value;
            if (!int.TryParse(mc[0].Value, out value))
                return r;

            // ตาชั่งรุ่นนี้ส่งค่าเป็นขั้นละ 10 เสมอ ค่าที่ไม่ลงตัวหรือเกินพิสัยคือข้อมูลเพี้ยน ให้ทิ้ง
            if (value % 10 != 0 || value > 100000)
                return r;

            r.Text = (value < 10) ? "0" : mc[0].Value;
            r.HasValue = true;
            return r;
        }

        // KRABI: ใช้บรรทัดสมบูรณ์บรรทัดสุดท้าย ถ้าเพี้ยนให้ถอยไปบรรทัดก่อนหน้า
        private static ParseResult ParseLineFrame(HandlerInfo h, string raw)
        {
            ParseResult r = new ParseResult();
            if (string.IsNullOrEmpty(raw))
                return r;

            Regex re = new Regex(h.FrameRegex);
            int end = raw.LastIndexOfAny(LineBreaks);
            while (end > 0)
            {
                int start = raw.LastIndexOfAny(LineBreaks, end - 1) + 1;
                string line = raw.Substring(start, end - start);
                // รูปแบบ 20: ตาชั่งส่ง STX/อักขระควบคุมนำหน้า '(' ตัดทิ้งก่อนเทียบ (รูปแบบ 17 คงเดิม)
                if (h.StripParityBit)
                    line = line.Trim(FrameControlChars);
                Match m = re.Match(line);
                if (m.Success)
                {
                    // รูปแบบ 21 ฟิลด์ความกว้างคงที่มีช่องว่างนำหน้า ตัดออก แล้วต้องเหลือตัวเลขล้วน ไม่งั้นถือว่าบรรทัดเพี้ยน
                    string w = m.Groups["weight"].Value.Trim(' ');
                    if (!Regex.IsMatch(w, @"^[-+]?\d+$"))
                    {
                        end = (start > 0) ? start - 1 : -1;
                        continue;
                    }
                    bool neg = w.StartsWith("-");
                    string digits = w.TrimStart('+', '-').TrimStart('0');
                    if (digits.Length == 0)
                        digits = "0";
                    // รูปแบบ 21: ตาชั่งแสดงขั้นละ 10 แต่ส่งค่าละเอียดกว่ามา (ส่ง 95 หน้าจอแสดง 90) ปัดลงให้ตรงหน้าจอ
                    long val;
                    if (h.RoundDownStep > 1 && long.TryParse(digits, out val))
                        digits = (val - val % h.RoundDownStep).ToString();
                    r.IsNegative = neg && digits != "0";
                    r.Text = r.IsNegative ? "-" + digits : digits;
                    r.HasValue = true;
                    return r;
                }
                end = (start > 0) ? start - 1 : -1;
            }
            return r;
        }

        // JOB ขาออก (เหมือน JobOutQMarker ใน STOCK): ตัดถึง Terminator (ETB) ตัวสุดท้าย แล้วหา q ตัวสุดท้าย
        // ค่าที่ไม่ลงตัว 10 หรือเกินพิสัยถือว่าเพี้ยน แต่ตัดหลักท้ายทิ้งแล้วใช้ต่อแทนการปัดทิ้งทั้งค่า (ต่างจาก ValidatedPQ)
        private static ParseResult ParseJobQ(HandlerInfo h, string text)
        {
            ParseResult r = new ParseResult();
            if (string.IsNullOrEmpty(text))
                return r;

            string window = text;
            if (!string.IsNullOrEmpty(h.Terminator))
            {
                int end = window.LastIndexOf(h.Terminator, StringComparison.Ordinal);
                if (end < 0)
                    return r;
                window = window.Remove(end);
            }

            int qp = window.LastIndexOf('q');
            if (qp < 0)
                return r;
            window = window.Substring(qp);

            MatchCollection mc = Regex.Matches(window, h.Pattern);
            if (mc.Count == 0)
                return r;

            int value;
            if (!int.TryParse(mc[0].Value, out value))
                return r;

            string v = mc[0].Value;
            if (value % 10 != 0 || value > 100000)
                v = v.Length > 1 ? v.Remove(v.Length - 1) : "0";
            else if (value < 10)
                v = "0";
            else
                v = v.TrimStart('0').PadLeft(1, '0');

            r.Text = v;
            r.HasValue = true;
            return r;
        }

        // TYM: หา marker แล้วอ่านตัวเลขความกว้างคงที่ที่มีทศนิยมแฝงอยู่ท้ายฟิลด์
        private static ParseResult ParseLineMarker(HandlerInfo h, string data)
        {
            ParseResult r = new ParseResult();
            if (string.IsNullOrEmpty(data))
                return r;

            string[] lines = data.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            int last = lines.Length - 1;
            // บรรทัดสุดท้ายที่ยังไม่ขึ้นบรรทัดใหม่ถือว่ารับมาไม่ครบ
            if (!(data.EndsWith("\n") || data.EndsWith("\r")))
                last--;

            for (int i = last; i >= 0; i--)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line))
                    continue;

                int mp = line.LastIndexOf(h.Marker, StringComparison.Ordinal);
                if (mp < 0)
                    continue;

                int pos = mp + h.Marker.Length;
                while (pos < line.Length && char.IsWhiteSpace(line[pos]))
                    pos++;

                int start = pos;
                while (pos < line.Length && char.IsDigit(line[pos]))
                    pos++;
                if (pos == start)
                    continue;

                string digits = line.Substring(start, pos - start);
                if (digits.Length != h.FieldLength)
                    continue;   // รับมาไม่ครบฟิลด์ ลองบรรทัดก่อนหน้า

                string intPart = digits.Substring(0, digits.Length - h.DecimalPlaces);
                string trimmed = intPart.TrimStart('0');
                r.Text = (trimmed.Length == 0) ? "0" : trimmed;
                r.HasValue = true;
                return r;
            }
            return r;
        }
    }
}
