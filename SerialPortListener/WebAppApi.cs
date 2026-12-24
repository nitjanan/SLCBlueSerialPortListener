using System;
using System.Data.Odbc;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SerialPortListener
{
    // เลือก base_api ของ web app กลาง : ใช้ id = 3 เป็นหลัก ถ้าต่อ id = 3 ไม่ได้ (ไม่มี url / login ไม่ผ่าน / server ไม่ตอบ)
    // ให้กลับไปใช้ id = 1 เหมือนเดิม ; จำผลไว้ชั่วคราว เพื่อไม่ต้องลอง login ทุกครั้งที่อ่านค่า base_api
    public static class WebAppApi
    {
        public const int PrimaryId = 3;
        public const int FallbackId = 1;

        private static readonly TimeSpan CacheWhenOk = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan CacheWhenFail = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

        private static readonly object gate = new object();
        private static int cachedId = FallbackId;
        private static DateTime cachedUntil = DateTime.MinValue;

        // id ของ base_api ที่ใช้ต่อ web app ตอนนี้ (3 หรือ 1)
        public static int Id
        {
            get
            {
                lock (gate)
                {
                    if (DateTime.Now < cachedUntil)
                        return cachedId;

                    bool ok = false;
                    try
                    {
                        ok = CanConnectPrimary();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("WebAppApi: base_api id=" + PrimaryId + " check failed : " + ex.Message);
                    }

                    cachedId = ok ? PrimaryId : FallbackId;
                    cachedUntil = DateTime.Now + (ok ? CacheWhenOk : CacheWhenFail);
                    return cachedId;
                }
            }
        }

        // ให้เช็คใหม่ครั้งถัดไป (เช่น หลังแก้ค่า base_api)
        public static void Reset()
        {
            lock (gate)
                cachedUntil = DateTime.MinValue;
        }

        private static bool CanConnectPrimary()
        {
            string url = "", username = "", password = "";

            Datalayer dl = new Datalayer();
            if (!dl.connect())
                return false;
            try
            {
                using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                {
                    cmd.CommandText = "SELECT url, username, password FROM base_api WHERE id = " + PrimaryId;
                    using (OdbcDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            url = reader["url"].ToString().Trim();
                            username = reader["username"].ToString();
                            password = reader["password"].ToString();
                        }
                    }
                }
            }
            finally
            {
                dl.close();
            }

            if (string.IsNullOrWhiteSpace(url))
                return false;

            // Task.Run กัน deadlock เมื่อถูกเรียกแบบ sync จาก UI thread
            return Task.Run(() => TryLoginAsync(url, username, password)).GetAwaiter().GetResult();
        }

        private static async Task<bool> TryLoginAsync(string url, string username, string password)
        {
            using (HttpClient client = new HttpClient { Timeout = CheckTimeout })
            {
                WeightMirrorSync.AddUserAgent(client);   // WAF มองว่า request ไม่มี User-Agent เป็นบอท
                string loginJson = JsonConvert.SerializeObject(new { username, password });
                HttpResponseMessage resp = await client.PostAsync(
                    $"{url.TrimEnd('/')}/jwt/create/",
                    new StringContent(loginJson, Encoding.UTF8, "application/json")).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
        }
    }
}
