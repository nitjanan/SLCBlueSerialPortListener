using System;
using System.Collections.Generic;
using System.Data.Odbc;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SerialPortListener
{
    // ส่งข้อมูลชั่งจากคิว sync_outbox ขึ้นตาราง mirror บน web app ตลอดวัน
    // ไว้กู้ข้อมูลที่ยังไม่ได้อัพโหลดตอนเย็น เมื่อ local DB เสีย (ฟ้าผ่า/ไฟดับ)
    // ไม่ใช่การอัพโหลด weight จริง ขั้นตอนตอนเย็น (ucBackup.btULWeight) ยังเหมือนเดิม
    //
    // คิวถูกเติมโดย trigger ใน DB (sql/2026-11-23-weight-mirror-outbox.sql) จึงไม่ต้องแก้โค้ดบันทึกทุกจุด
    // ส่งไม่ได้ (เน็ตหลุด/server ล่ม) ข้อมูลค้างอยู่ในคิว รอบหน้าส่งใหม่เอง
    //
    // ไม่ให้ server บล็อก (เคยโดน WAF บล็อกเพราะยิง 404 ซ้ำ และหลายเครื่องใช้ฐานเดียวกันส่งซ้ำ) :
    //   - server เป็นคนกำหนด เปิด/ปิด, รอบ (5/10/15 นาทีตามปริมาณชั่ง), วินาทีที่เลื่อน, หยุดพัก
    //     (weightmirror/api/config/ ตอนเริ่ม และคีย์ next ในคำตอบของ bulk) ดู weight_mirror_schedule.py ฝั่ง Django
    //   - ส่งตรงวินาทีที่ server กำหนด ทุกสถานีจึงไม่ยิงพร้อมกัน
    //   - หลายเครื่องใช้ฐานเดียวกัน : ใช้ pg_try_advisory_lock ให้ส่งได้ทีละเครื่อง และเก็บสถานะไว้ในฐาน (sync_mirror_state)
    //   - error : 404/403 หยุด 12 ชม. ; 401 (login ใหม่แล้วยังไม่ผ่าน) หยุด 1 ชม. ; อื่นๆ รอนานขึ้นเท่าตัว สูงสุด 1 ชม.
    //   - ส่งค้างได้ไม่เกิน max_batches ชุดต่อรอบ (server กำหนด ค่าเริ่มต้น 3) ; ส่งเฉพาะตอนมีข้อมูล ; gzip ; ใช้ JWT ซ้ำ
    //   - batch_id : ถ้าคำตอบรอบก่อนไปไม่ถึง แล้วส่งชุดเดิมซ้ำ server จะไม่บันทึกซ้ำ
    public static class WeightMirrorSync
    {
        // ปิดระบบสำเนา weight_mirror ไว้ก่อน : ไม่ส่งข้อมูล, ไม่สร้าง sync_outbox/trigger, ลบ trigger ที่มีอยู่ออก, ซ่อนปุ่มกู้ข้อมูล
        // เปิดกลับ = เปลี่ยนเป็น true แล้ว build ใหม่ (ตอนเปิดโปรแกรม MigrationRunner จะสร้าง trigger กลับให้เอง)
        // เปิดแล้วก็ยังไม่ส่ง จนกว่า server จะเปิดให้ตาชั่งนี้ (admin : ตารางส่งสำเนาข้อมูลชั่ง)
        public static readonly bool Enabled = true;

        private const string MirrorEndpoint = "/weightmirror/api/bulk/";
        private const string ConfigEndpoint = "/weightmirror/api/config/";
        private const int BatchSize = 200;
        private const int MaxErrorLength = 500;

        // ค่าก่อน server ตอบ / server ไม่ได้ส่งมา
        private const int DefaultIntervalMin = 10;
        private const int DefaultMaxBatches = 3;
        private const int MaxBatchesLimit = 10;
        private const int MinIntervalMin = 1;
        private const int MaxIntervalMin = 120;
        private const int SlotJitterMaxSec = 15;           // สุ่มเพิ่มเล็กน้อยหลังวินาทีที่กำหนด
        private const int MaxTimerDelayMin = 60;           // ตื่นมาดูสถานะในฐานอย่างน้อยชั่วโมงละครั้ง
        private static readonly TimeSpan ConfigRefreshWhenOff = TimeSpan.FromMinutes(60);
        private static readonly TimeSpan ConfigRefreshWhenOn = TimeSpan.FromHours(6);
        private static readonly TimeSpan PauseNotFound = TimeSpan.FromHours(12);
        private static readonly TimeSpan PauseUnauthorized = TimeSpan.FromHours(1);
        private const int MaxBackoffMin = 60;

        // คีย์ advisory lock : ให้ส่งทีละเครื่องต่อฐาน
        private const int LockKey1 = 7301;
        private const int LockKey2 = 1;

        // WAF รุ่นใหม่มักมองว่า request ที่ไม่มี User-Agent เป็นบอท จึงใส่ทุก request
        // รูปแบบ : SLC-Scale/<เวอร์ชันโปรแกรม> (<ชื่อโปรแกรม>; <รหัสตาชั่ง>)  เช่น SLC-Scale/72.0.30 (SerialPortListenerM; W1V)
        // ผู้ดูแล WAF ใช้เขียนกฎยกเว้นได้ และดู log แล้วรู้ว่ามาจากตาชั่งไหน
        private static readonly string AppVersion = SafeToken(typeof(WeightMirrorSync).Assembly.GetName().Version?.ToString(), "0");
        private static readonly string AppProduct = SafeToken(
            (Attribute.GetCustomAttribute(typeof(WeightMirrorSync).Assembly, typeof(System.Reflection.AssemblyProductAttribute))
                as System.Reflection.AssemblyProductAttribute)?.Product, "SerialPortListener");

        internal static readonly HttpClient Client = CreateClient();   // ต้องอยู่หลัง AppVersion/AppProduct (static เริ่มตามลำดับ)

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            AddUserAgent(client);
            return client;
        }

        // ใส่ User-Agent (ไม่มีรหัสตาชั่ง) ให้ HttpClient อื่นที่คุยกับ web app เดียวกัน เช่น WebAppApi
        internal static void AddUserAgent(HttpClient client)
        {
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SLC-Scale", AppVersion));
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(" + AppProduct + ")"));
        }

        // ใส่ User-Agent พร้อมรหัสตาชั่งลงใน request (แทนค่าเริ่มต้นของ Client ที่ไม่มีรหัสตาชั่ง)
        internal static void ApplyUserAgent(HttpRequestMessage request, ApiConfig cfg)
        {
            string station = SafeToken(cfg?.StationCode, "");
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SLC-Scale", AppVersion));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue(
                "(" + AppProduct + (station.Length > 0 ? "; " + station : "") + ")"));
        }

        // เหลือเฉพาะตัวอักษรที่ใส่ใน header ได้แน่นอน (รหัสตาชั่ง/ชื่อโปรแกรมมาจากฐานและ assembly)
        private static string SafeToken(string s, string fallback)
        {
            string t = Regex.Replace(s ?? "", @"[^A-Za-z0-9._\-]", "");
            if (t.Length > 40)
                t = t.Substring(0, 40);
            return t.Length > 0 ? t : fallback;
        }

        private static readonly object TimerLock = new object();
        private static readonly Random Rnd = new Random();
        private static Timer _timer;
        private static int _running;
        private static string _token;
        private static string _tokenBaseUrl;
        private static bool _useGzip = true;
        private static MirrorState _state = MirrorState.Default(null);

        public static int PendingCount { get; private set; }
        public static DateTime? LastSuccessAt { get; private set; }
        public static string LastError { get; private set; }

        // เรียกจาก thread ของ timer ; ฝั่ง UI ต้อง BeginInvoke เอง
        public static event EventHandler StatusChanged;

        public static void Start()
        {
            if (!Enabled)
                return;
            lock (TimerLock)
            {
                if (_timer != null)
                    return;
                // รอบแรก : อ่านสถานะในฐาน + ถามค่าตั้งค่าจาก server แล้วค่อยนัดรอบถัดไปตามวินาทีที่ server กำหนด
                int firstMs;
                lock (Rnd) firstMs = Rnd.Next(5000, 60000);
                _timer = new Timer(_ => Tick(), null, firstMs, Timeout.Infinite);
            }
        }

        public static void Stop()
        {
            lock (TimerLock)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }

        private static void Tick()
        {
            RunSafe();
            int jitter;
            lock (Rnd) jitter = Rnd.Next(0, SlotJitterMaxSec + 1);
            TimeSpan delay = ComputeDelay(_state, DateTime.Now, jitter);
            lock (TimerLock)
            {
                _timer?.Change((long)delay.TotalMilliseconds, Timeout.Infinite);
            }
        }

        private static void RunSafe()
        {
            // รอบก่อนยังไม่เสร็จ (เน็ตช้า) ไม่ซ้อนรอบ
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return;
            try
            {
                RunOnceAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                LastError = Truncate(ex.Message);
                Trace.TraceWarning("WeightMirrorSync: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                StatusChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        // ----- ตารางเวลา -----

        internal class MirrorState
        {
            public bool ServerEnabled;
            public int IntervalMin = DefaultIntervalMin;
            public int OffsetSec;
            public int MaxBatches = DefaultMaxBatches;
            public DateTime? PauseUntil;        // server สั่งหยุด หรือเจอ 404/403/401
            public int BackoffLevel;
            public DateTime? BackoffUntil;      // error อื่นๆ รอนานขึ้นเท่าตัว
            public DateTime? ConfigCheckedAt;
            public string LastError;

            public static MirrorState Default(string stationCode)
            {
                return new MirrorState { OffsetSec = DefaultOffset(stationCode, DefaultIntervalMin) };
            }

            public DateTime? BlockedUntil(DateTime now)
            {
                DateTime? until = null;
                if (PauseUntil.HasValue && PauseUntil.Value > now)
                    until = PauseUntil;
                if (BackoffUntil.HasValue && BackoffUntil.Value > now && (until == null || BackoffUntil > until))
                    until = BackoffUntil;
                return until;
            }
        }

        // ก่อน server กำหนด : วินาทีเลื่อนคงที่จากรหัสตาชั่ง (แต่ละสถานีได้ไม่เท่ากัน)
        internal static int DefaultOffset(string stationCode, int intervalMin)
        {
            if (string.IsNullOrEmpty(stationCode))
                return 0;
            uint h = 2166136261;
            foreach (char c in stationCode)
                h = unchecked((h ^ c) * 16777619);
            return (int)(h % (uint)(intervalMin * 60));
        }

        // เวลาจนถึงรอบถัดไป : วินาทีของวัน ลบ offset แล้วหารรอบลงตัว (ทุกเครื่องของสถานีเดียวกันได้วินาทีเดียวกัน
        // เครื่องแรกที่ได้ lock เป็นคนส่ง) ; ถ้าหยุดพักอยู่ เลื่อนไปรอบแรกหลังหมดเวลาหยุด ; ไม่เกิน 60 นาที
        internal static TimeSpan ComputeDelay(MirrorState s, DateTime now, int jitterSec)
        {
            int periodSec = ClampInterval(s.IntervalMin) * 60;
            int offset = ((s.OffsetSec % periodSec) + periodSec) % periodSec;

            DateTime from = now;
            DateTime? blocked = s.BlockedUntil(now);
            if (blocked.HasValue)
                from = blocked.Value;

            double sod = (from - from.Date).TotalSeconds;
            double k = Math.Floor((sod - offset) / periodSec) + 1;
            DateTime next = from.Date.AddSeconds(k * periodSec + offset + jitterSec);
            if (next <= now)
                next = now.AddSeconds(1);

            TimeSpan delay = next - now;
            TimeSpan max = TimeSpan.FromMinutes(MaxTimerDelayMin);
            return delay > max ? max : delay;
        }

        private static int ClampInterval(int minutes)
        {
            return Math.Max(MinIntervalMin, Math.Min(MaxIntervalMin, minutes <= 0 ? DefaultIntervalMin : minutes));
        }

        // คีย์ next จาก server : {enabled, interval_min, offset_sec, pause_until, max_batches}
        internal static void ApplyNext(MirrorState s, JToken next, DateTime now)
        {
            if (next == null || next.Type != JTokenType.Object)
                return;
            s.ServerEnabled = next.Value<bool?>("enabled") ?? false;
            s.IntervalMin = ClampInterval(next.Value<int?>("interval_min") ?? DefaultIntervalMin);
            int period = s.IntervalMin * 60;
            s.OffsetSec = (((next.Value<int?>("offset_sec") ?? 0) % period) + period) % period;
            s.MaxBatches = Math.Max(1, Math.Min(MaxBatchesLimit, next.Value<int?>("max_batches") ?? DefaultMaxBatches));

            string pause = next.Value<string>("pause_until");
            DateTime p;
            if (!string.IsNullOrEmpty(pause) &&
                DateTime.TryParse(pause, CultureInfo.InvariantCulture, DateTimeStyles.None, out p) && p > now)
                s.PauseUntil = p;
            else
                s.PauseUntil = null;
            s.ConfigCheckedAt = now;
        }

        // error -> หยุดพักนานเท่าไร
        internal static void ApplyFailure(MirrorState s, int? statusCode, DateTime now, string error)
        {
            s.LastError = Truncate(error);
            if (statusCode == 404 || statusCode == 403 || statusCode == 405 || statusCode == 410)
            {
                // endpoint ยังไม่ deploy / ไม่มีสิทธิ์ / WAF บล็อก : ยิงซ้ำไม่ช่วย และทำให้โดนบล็อกนานขึ้น
                s.PauseUntil = now + PauseNotFound;
                return;
            }
            if (statusCode == 401 || statusCode == 429)
            {
                s.PauseUntil = now + PauseUnauthorized;
                return;
            }
            s.BackoffLevel = Math.Min(s.BackoffLevel + 1, 10);
            double minutes = Math.Min(MaxBackoffMin, ClampInterval(s.IntervalMin) * Math.Pow(2, s.BackoffLevel - 1));
            s.BackoffUntil = now.AddMinutes(minutes);
        }

        internal static void ApplySuccess(MirrorState s)
        {
            s.BackoffLevel = 0;
            s.BackoffUntil = null;
            s.LastError = null;
        }

        internal static bool ConfigDue(MirrorState s, DateTime now)
        {
            if (!s.ConfigCheckedAt.HasValue || s.ConfigCheckedAt.Value > now)
                return true;
            TimeSpan age = now - s.ConfigCheckedAt.Value;
            return age >= (s.ServerEnabled ? ConfigRefreshWhenOn : ConfigRefreshWhenOff);
        }

        internal class MirrorHttpException : Exception
        {
            public readonly int? StatusCode;

            public MirrorHttpException(int? statusCode, string message) : base(message)
            {
                StatusCode = statusCode;
            }
        }

        // ----- รอบส่ง -----

        internal static async Task RunOnceAsync()
        {
            Datalayer dl = new Datalayer();
            if (!dl.connect())
                throw new Exception("เชื่อมต่อฐานข้อมูลไม่ได้");
            bool locked = false;
            OdbcConnection conn = null;
            try
            {
                conn = dl.sqlConn();
                // หลายเครื่องใช้ฐานเดียวกัน : เครื่องอื่นกำลังส่งอยู่ ข้ามรอบนี้ (คิวเดียวกัน ไม่ต้องส่งซ้ำ)
                locked = TryLock(conn);
                if (!locked)
                    return;

                // ตาราง/trigger หายระหว่างใช้งาน (เช่นกู้ฐานจาก backup เก่า) สร้างใหม่ให้เลย ไม่ต้องรอเปิดโปรแกรมใหม่
                if (!MigrationRunner.IsWeightMirrorInstalled(conn))
                    MigrationRunner.RunWeightMirrorMigration(conn);

                EnsureStateTable(conn);
                MirrorState state = LoadState(conn, ReadStationCode(conn));
                _state = state;

                // ไม่มีอะไรต้องคุยกับ server : จบเลย ไม่แตะ base_api (WebAppApi.Id เช็ค server ด้วยการ login)
                DateTime now = DateTime.Now;
                if (state.BlockedUntil(now).HasValue)
                    return;
                bool configDue = ConfigDue(state, now);
                if (!configDue && (!state.ServerEnabled || CountPending(conn) == 0))
                {
                    PurgeSent(conn);
                    return;
                }

                ApiConfig cfg = ReadConfig(conn);
                if (string.IsNullOrWhiteSpace(cfg.BaseUrl))
                    return;

                if (configDue)
                {
                    try
                    {
                        ApplyNext(state, await FetchConfigAsync(cfg), DateTime.Now);
                        ApplySuccess(state);
                    }
                    catch (Exception ex)
                    {
                        ApplyFailure(state, (ex as MirrorHttpException)?.StatusCode, DateTime.Now, ex.Message);
                        SaveState(conn, state);
                        throw;
                    }
                    SaveState(conn, state);
                }

                if (!state.ServerEnabled || state.BlockedUntil(DateTime.Now).HasValue)
                    return;

                for (int i = 0; i < state.MaxBatches; i++)
                {
                    List<OutboxRow> rows = ReadPending(conn);
                    if (rows.Count == 0)
                        break;

                    JToken next;
                    try
                    {
                        next = await SendAsync(cfg, rows, CountPending(conn), state.LastError);
                    }
                    catch (Exception ex)
                    {
                        MarkFailed(conn, rows, ex.Message);
                        ApplyFailure(state, (ex as MirrorHttpException)?.StatusCode, DateTime.Now, ex.Message);
                        SaveState(conn, state);
                        throw;
                    }

                    MarkSent(conn, rows);
                    ApplySuccess(state);
                    ApplyNext(state, next, DateTime.Now);
                    SaveState(conn, state);
                    LastSuccessAt = DateTime.Now;
                    LastError = null;

                    if (rows.Count < BatchSize || !state.ServerEnabled || state.BlockedUntil(DateTime.Now).HasValue)
                        break;
                }

                PurgeSent(conn);
            }
            finally
            {
                if (conn != null)
                {
                    try { PendingCount = CountPending(conn); } catch { }
                    if (locked)
                        Unlock(conn);
                }
                dl.close();
            }
        }

        private static void PurgeSent(OdbcConnection conn)
        {
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM sync_outbox WHERE sent_at < now() - interval '7 days'";
                cmd.ExecuteNonQuery();
            }
        }

        private static string ReadStationCode(OdbcConnection conn)
        {
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT code FROM base_weight_station WHERE base_weight_station_id = 1";
                return (cmd.ExecuteScalar() ?? "").ToString().Trim();
            }
        }

        private static bool TryLock(OdbcConnection conn)
        {
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT pg_try_advisory_lock(" + LockKey1 + ", " + LockKey2 + ")";
                object v = cmd.ExecuteScalar();
                return v is bool ? (bool)v : string.Equals(Convert.ToString(v), "1") ||
                                             string.Equals(Convert.ToString(v), "true", StringComparison.OrdinalIgnoreCase);
            }
        }

        private static void Unlock(OdbcConnection conn)
        {
            try
            {
                using (OdbcCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT pg_advisory_unlock(" + LockKey1 + ", " + LockKey2 + ")";
                    cmd.ExecuteScalar();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("WeightMirrorSync.Unlock: " + ex.Message);
            }
        }

        // ----- สถานะในฐาน (ใช้ร่วมกันทุกเครื่องที่ต่อฐานเดียวกัน) -----

        private static void EnsureStateTable(OdbcConnection conn)
        {
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS sync_mirror_state (
                        id integer PRIMARY KEY,
                        server_enabled boolean NOT NULL DEFAULT false,
                        interval_min integer NOT NULL DEFAULT 10,
                        offset_sec integer,
                        max_batches integer NOT NULL DEFAULT 3,
                        pause_until timestamp,
                        backoff_level integer NOT NULL DEFAULT 0,
                        backoff_until timestamp,
                        config_checked_at timestamp,
                        last_error text,
                        updated_at timestamp NOT NULL DEFAULT now()
                    );
                    INSERT INTO sync_mirror_state (id) VALUES (1) ON CONFLICT (id) DO NOTHING;";
                cmd.ExecuteNonQuery();
            }
        }

        private static MirrorState LoadState(OdbcConnection conn, string stationCode)
        {
            MirrorState s = MirrorState.Default(stationCode);
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT server_enabled, interval_min, offset_sec, max_batches, pause_until, backoff_level," +
                                  " backoff_until, config_checked_at, last_error FROM sync_mirror_state WHERE id = 1";
                using (OdbcDataReader r = cmd.ExecuteReader())
                {
                    if (!r.Read())
                        return s;
                    s.ServerEnabled = ToBool(r["server_enabled"]);
                    s.IntervalMin = ClampInterval(Convert.ToInt32(r["interval_min"]));
                    s.OffsetSec = r["offset_sec"] == DBNull.Value ? DefaultOffset(stationCode, s.IntervalMin)
                                                                  : Convert.ToInt32(r["offset_sec"]);
                    s.MaxBatches = Math.Max(1, Math.Min(MaxBatchesLimit, Convert.ToInt32(r["max_batches"])));
                    s.PauseUntil = ToDate(r["pause_until"]);
                    s.BackoffLevel = Convert.ToInt32(r["backoff_level"]);
                    s.BackoffUntil = ToDate(r["backoff_until"]);
                    s.ConfigCheckedAt = ToDate(r["config_checked_at"]);
                    s.LastError = r["last_error"] == DBNull.Value ? null : r["last_error"].ToString();
                }
            }
            return s;
        }

        private static void SaveState(OdbcConnection conn, MirrorState s)
        {
            _state = s;
            try
            {
                using (OdbcCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE sync_mirror_state SET server_enabled = ?, interval_min = ?, offset_sec = ?," +
                                      " max_batches = ?, pause_until = ?, backoff_level = ?, backoff_until = ?," +
                                      " config_checked_at = ?, last_error = ?, updated_at = now() WHERE id = 1";
                    cmd.Parameters.Add("", OdbcType.Bit).Value = s.ServerEnabled;
                    cmd.Parameters.Add("", OdbcType.Int).Value = s.IntervalMin;
                    cmd.Parameters.Add("", OdbcType.Int).Value = s.OffsetSec;
                    cmd.Parameters.Add("", OdbcType.Int).Value = s.MaxBatches;
                    cmd.Parameters.Add("", OdbcType.DateTime).Value = (object)s.PauseUntil ?? DBNull.Value;
                    cmd.Parameters.Add("", OdbcType.Int).Value = s.BackoffLevel;
                    cmd.Parameters.Add("", OdbcType.DateTime).Value = (object)s.BackoffUntil ?? DBNull.Value;
                    cmd.Parameters.Add("", OdbcType.DateTime).Value = (object)s.ConfigCheckedAt ?? DBNull.Value;
                    cmd.Parameters.Add("", OdbcType.NText).Value = (object)s.LastError ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("WeightMirrorSync.SaveState: " + ex.Message);
            }
        }

        private static bool ToBool(object v)
        {
            if (v == null || v == DBNull.Value)
                return false;
            if (v is bool)
                return (bool)v;
            string s = v.ToString().Trim();
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("t", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTime? ToDate(object v)
        {
            if (v == null || v == DBNull.Value)
                return null;
            if (v is DateTime)
                return (DateTime)v;
            DateTime d;
            return DateTime.TryParse(v.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }

        internal class ApiConfig
        {
            public string BaseUrl, Username, Password, CompCode, MineCode, StationCode;
        }

        private class OutboxRow
        {
            public long Id;
            public int Rev;
            public string TableName, RowId, Action, Payload, QueuedAt;
        }

        // base_api id = 3 (หรือ 1 ถ้าต่อ 3 ไม่ได้) : web app กลาง (login + comp_code) ; id = 2 comp_code = เหมืองของตาชั่งนี้
        internal static ApiConfig ReadConfig(OdbcConnection conn)
        {
            var cfg = new ApiConfig();
            // web app กลาง : ใช้ id = 3 ถ้าต่อได้ ไม่งั้นใช้ id = 1 (ดู WebAppApi.cs)
            int webAppId = WebAppApi.Id;
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, url, username, password, comp_code FROM base_api WHERE id IN (" + webAppId + ", 2)";
                using (OdbcDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        int id = Convert.ToInt32(reader["id"]);
                        if (id == webAppId)
                        {
                            cfg.BaseUrl = reader["url"].ToString().TrimEnd('/');
                            cfg.Username = reader["username"].ToString();
                            cfg.Password = reader["password"].ToString();
                            cfg.CompCode = reader["comp_code"].ToString();
                        }
                        else
                        {
                            cfg.MineCode = reader["comp_code"].ToString();
                        }
                    }
                }
            }

            // รหัสตาชั่ง (แบบเดียวกับ MainForm.findBWS) ตาชั่งหลายตัวใช้ comp_code เดียวกัน ตอนกู้ต้องแยกตัวนี้
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT code FROM base_weight_station WHERE base_weight_station_id = 1";
                cfg.StationCode = (cmd.ExecuteScalar() ?? "").ToString().Trim();
            }
            return cfg;
        }

        private static List<OutboxRow> ReadPending(OdbcConnection conn)
        {
            var rows = new List<OutboxRow>();
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT id, rev, table_name, row_id, action, payload::text AS payload,
                           to_char(created_at, 'YYYY-MM-DD""T""HH24:MI:SSOF') AS queued_at
                    FROM sync_outbox
                    WHERE sent_at IS NULL
                    ORDER BY id
                    LIMIT " + BatchSize;
                using (OdbcDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add(new OutboxRow
                        {
                            Id = Convert.ToInt64(reader["id"]),
                            Rev = Convert.ToInt32(reader["rev"]),
                            TableName = reader["table_name"].ToString(),
                            RowId = reader["row_id"].ToString(),
                            Action = reader["action"].ToString().Trim(),
                            Payload = reader["payload"] == DBNull.Value ? null : reader["payload"].ToString(),
                            QueuedAt = reader["queued_at"].ToString(),
                        });
                    }
                }
            }
            return rows;
        }

        private static int CountPending(OdbcConnection conn)
        {
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sync_outbox WHERE sent_at IS NULL";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        // เทียบ rev ด้วย : ถ้าระหว่างส่งมีการแก้รายการเดิมอีก (rev เพิ่ม) แถวนั้นยังค้างในคิว รอบหน้าส่งเวอร์ชันใหม่
        private static void MarkSent(OdbcConnection conn, List<OutboxRow> rows)
        {
            string keys = string.Join(",", rows.Select(r =>
                "(" + r.Id.ToString(CultureInfo.InvariantCulture) + "," + r.Rev.ToString(CultureInfo.InvariantCulture) + ")"));
            using (OdbcCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "UPDATE sync_outbox SET sent_at = now(), last_error = NULL " +
                                  "WHERE (id, rev) IN (VALUES " + keys + ")";
                cmd.ExecuteNonQuery();
            }
        }

        private static void MarkFailed(OdbcConnection conn, List<OutboxRow> rows, string error)
        {
            try
            {
                string ids = string.Join(",", rows.Select(r => r.Id.ToString(CultureInfo.InvariantCulture)));
                using (OdbcCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE sync_outbox SET attempts = attempts + 1, last_error = ? WHERE id IN (" + ids + ")";
                    cmd.Parameters.AddWithValue("", Truncate(error));
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("WeightMirrorSync.MarkFailed: " + ex.Message);
            }
        }

        // ค่าในสำเนาต้องตรงกับในเครื่องทุกตัวอักษร : ทศนิยมอ่านเป็น decimal (0.000 ไม่กลายเป็น 0.0)
        // และไม่แปลง string วันที่เป็น DateTime (2026-11-03 ไม่กลายเป็น 2026-11-03T00:00:00)
        private static JToken ParsePayload(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json))
            {
                FloatParseHandling = FloatParseHandling.Decimal,
                DateParseHandling = DateParseHandling.None,
            })
            {
                return JToken.ReadFrom(reader);
            }
        }

        // ชุดเดิม (แถวเดิม rev เดิม) ได้ batch_id เดิมเสมอ : ส่งซ้ำแล้ว server ไม่บันทึกซ้ำ ; แก้แถวใด = ชุดใหม่
        private static string BatchId(ApiConfig cfg, List<OutboxRow> rows)
        {
            string keys = string.Join(",", rows.Select(r => r.Id.ToString(CultureInfo.InvariantCulture) + ":" +
                                                             r.Rev.ToString(CultureInfo.InvariantCulture)));
            string hash;
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(keys));
                hash = string.Concat(h.Take(6).Select(b => b.ToString("x2")));
            }
            string who = string.IsNullOrEmpty(cfg.StationCode) ? cfg.CompCode : cfg.StationCode;
            string id = who + "-" + rows[0].Id.ToString(CultureInfo.InvariantCulture) + "-" +
                        rows[rows.Count - 1].Id.ToString(CultureInfo.InvariantCulture) + "-" + hash;
            return id.Length <= 80 ? id : id.Substring(id.Length - 80);
        }

        // คืนคีย์ next จากคำตอบของ server (null = server ไม่ได้ส่งมา)
        private static async Task<JToken> SendAsync(ApiConfig cfg, List<OutboxRow> rows, int pending, string lastError)
        {
            var items = new JArray();
            foreach (OutboxRow r in rows)
            {
                items.Add(new JObject
                {
                    ["table_name"] = r.TableName,
                    ["row_id"] = r.RowId,
                    ["action"] = r.Action,
                    ["rev"] = r.Rev,
                    ["queued_at"] = r.QueuedAt,
                    ["payload"] = r.Payload == null ? (JToken)JValue.CreateNull() : ParsePayload(r.Payload),
                });
            }
            var body = new JObject
            {
                ["batch_id"] = BatchId(cfg, rows),
                ["comp_code"] = cfg.CompCode,
                ["mine_code"] = cfg.MineCode,
                ["station_code"] = cfg.StationCode,
                ["pending"] = pending,
                ["last_error"] = lastError ?? "",
                ["items"] = items,
            };
            byte[] json = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));

            HttpResponseMessage response = await PostAsync(cfg, json, retryOnUnauthorized: true);

            // server ยังไม่รองรับ gzip : ส่งแบบไม่บีบอัดไปก่อน
            if (_useGzip && response.StatusCode == HttpStatusCode.UnsupportedMediaType)
            {
                _useGzip = false;
                response = await PostAsync(cfg, json, retryOnUnauthorized: true);
            }

            string text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new MirrorHttpException((int)response.StatusCode,
                    "MIRROR API " + (int)response.StatusCode + " : " + ShortErrorBody(text));
            try
            {
                return JObject.Parse(text)["next"];
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static async Task<JToken> FetchConfigAsync(ApiConfig cfg)
        {
            string url = cfg.BaseUrl + ConfigEndpoint + "?station_code=" + Uri.EscapeDataString(cfg.StationCode ?? "");
            HttpResponseMessage response = await GetAsync(cfg, url, retryOnUnauthorized: true);
            string text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new MirrorHttpException((int)response.StatusCode,
                    "MIRROR CONFIG " + (int)response.StatusCode + " : " + ShortErrorBody(text));
            JToken next;
            try
            {
                next = JObject.Parse(text)["next"];
            }
            catch (JsonException)
            {
                next = null;
            }
            if (next == null || next.Type != JTokenType.Object)
                throw new MirrorHttpException(null, "MIRROR CONFIG : ไม่มีค่า next");
            return next;
        }

        private static async Task<HttpResponseMessage> GetAsync(ApiConfig cfg, string url, bool retryOnUnauthorized)
        {
            string token = await GetTokenAsync(cfg);
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            ApplyUserAgent(request, cfg);
            HttpResponseMessage response = await Client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized && retryOnUnauthorized)
            {
                _token = null;
                return await GetAsync(cfg, url, retryOnUnauthorized: false);
            }
            return response;
        }

        private static async Task<HttpResponseMessage> PostAsync(ApiConfig cfg, byte[] json, bool retryOnUnauthorized)
        {
            string token = await GetTokenAsync(cfg);

            var request = new HttpRequestMessage(HttpMethod.Post, cfg.BaseUrl + MirrorEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            ApplyUserAgent(request, cfg);
            ByteArrayContent content = new ByteArrayContent(_useGzip ? Gzip(json) : json);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            if (_useGzip)
                content.Headers.ContentEncoding.Add("gzip");
            request.Content = content;

            HttpResponseMessage response = await Client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized && retryOnUnauthorized)
            {
                // token หมดอายุ : login ใหม่ครั้งเดียว
                _token = null;
                return await PostAsync(cfg, json, retryOnUnauthorized: false);
            }
            return response;
        }

        // หน้า error ของ Django (DEBUG) เป็น HTML หลายร้อย KB ใส่ MessageBox ทั้งหน้าแล้วโปรแกรมค้าง
        // เอาแค่ exception_value / <title> หรือ 300 ตัวอักษรแรก
        internal static string ShortErrorBody(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return "";
            if (body.TrimStart().StartsWith("<"))
            {
                Match m = Regex.Match(body, "class=\"exception_value\">(.*?)</", RegexOptions.Singleline);
                if (!m.Success)
                    m = Regex.Match(body, "<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                body = m.Success ? WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "\\s+", " ")).Trim() : "(หน้า HTML)";
            }
            return body.Length <= 300 ? body : body.Substring(0, 300) + "...";
        }

        internal static void ClearToken()
        {
            _token = null;
        }

        internal static async Task<string> GetTokenAsync(ApiConfig cfg)
        {
            if (_token != null && _tokenBaseUrl == cfg.BaseUrl)
                return _token;

            string loginJson = JsonConvert.SerializeObject(new { username = cfg.Username, password = cfg.Password });
            var loginRequest = new HttpRequestMessage(HttpMethod.Post, cfg.BaseUrl + "/jwt/create/")
            {
                Content = new StringContent(loginJson, Encoding.UTF8, "application/json")
            };
            ApplyUserAgent(loginRequest, cfg);
            HttpResponseMessage response = await Client.SendAsync(loginRequest);
            if (!response.IsSuccessStatusCode)
            {
                // รหัสผิด (Django ตอบ 401) นับเป็น 401 : หยุด 1 ชม. ไม่ login รัวๆ
                int code = (int)response.StatusCode;
                throw new MirrorHttpException(code == 400 ? 401 : code, "JWT ERROR : " + code);
            }

            string token = JObject.Parse(await response.Content.ReadAsStringAsync())["access"]?.ToString();
            if (string.IsNullOrEmpty(token))
                throw new MirrorHttpException(null, "JWT ERROR : ไม่มี access token");

            _token = token;
            _tokenBaseUrl = cfg.BaseUrl;
            return token;
        }

        private static byte[] Gzip(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                    gz.Write(data, 0, data.Length);
                return ms.ToArray();
            }
        }

        private static string Truncate(string s)
        {
            if (s == null)
                return null;
            return s.Length <= MaxErrorLength ? s : s.Substring(0, MaxErrorLength);
        }
    }
}
