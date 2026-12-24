using System;
using System.Collections.Generic;
using System.Data.Odbc;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SerialPortListener
{
    // ดึงยอดตามใบสั่งขายจาก web app ; ไม่เก็บลง local DB
    public static class SaleOrderReportApi
    {
        // เลือก item ที่มีใบส่งของของเหมืองนี้ในช่วงวันที่ ; customerCode / saleNo ว่างได้
        // throw เมื่อเชื่อมต่อ / login / API ไม่สำเร็จ : ผู้เรียกต้องไม่เปิดรายงานที่ข้อมูลไม่ครบ
        public static async Task<List<SaleOrderReportItem>> FetchAsync(
            Datalayer dl, DateTime from, DateTime to, string customerCode, string saleNo)
        {
            string baseUrl = "", username = "", password = "", compCode = "";

            dl.connect();
            try
            {
                using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                {
                    cmd.CommandText = "SELECT url, username, password, comp_code FROM base_api WHERE id = " + WebAppApi.Id;
                    using (OdbcDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            baseUrl = reader["url"].ToString().Trim().TrimEnd('/');
                            username = reader["username"].ToString();
                            password = reader["password"].ToString();
                            compCode = reader["comp_code"].ToString().Trim();
                        }
                    }
                }
            }
            finally
            {
                dl.close();
            }
            if (baseUrl == "" || compCode == "")
                throw new Exception("ยังไม่ได้ตั้งค่า url หรือ comp_code ใน base_api");

            using (HttpClient client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(30);

                string loginJson = JsonConvert.SerializeObject(new { username, password });
                HttpResponseMessage login = await client.PostAsync(
                    $"{baseUrl}/jwt/create/", new StringContent(loginJson, Encoding.UTF8, "application/json"));
                if (!login.IsSuccessStatusCode)
                    throw new Exception($"เข้าสู่ระบบเว็บไม่สำเร็จ (HTTP {(int)login.StatusCode})");
                string token = JObject.Parse(await login.Content.ReadAsStringAsync())["access"]?.ToString();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                string url = $"{baseUrl}/saleorder/summary/api/by/comp/" +
                    $"?comp_code={Uri.EscapeDataString(compCode)}" +
                    $"&date_from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
                    $"&date_to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
                    $"&customer_code={Uri.EscapeDataString((customerCode ?? "").Trim())}" +
                    $"&sale_no={Uri.EscapeDataString((saleNo ?? "").Trim())}";
                var noDateParse = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
                var items = new List<SaleOrderReportItem>();

                // เว็บแบ่งหน้าละ 100 item : ดึงจนไม่มี next ไม่งั้นรายงานขาด
                for (int page = 1; ; page++)
                {
                    HttpResponseMessage response = await client.GetAsync($"{url}&page={page}");
                    if (!response.IsSuccessStatusCode)
                        throw new Exception(response.StatusCode == System.Net.HttpStatusCode.NotFound
                            ? "เว็บยังไม่มีหน้ายอดตามใบสั่งขาย (HTTP 404)"
                            : $"เว็บตอบกลับ HTTP {(int)response.StatusCode}");

                    var data = JsonConvert.DeserializeObject<MainForm.DRFPaginationResponse<SaleOrderReportItem>>(
                        await response.Content.ReadAsStringAsync(), noDateParse);
                    if (data?.results == null)
                        throw new Exception("เว็บตอบกลับข้อมูลที่อ่านไม่ได้");
                    items.AddRange(data.results);
                    if (string.IsNullOrEmpty(data.next))
                        return items;
                }
            }
        }
    }
}
