using System;
using System.Collections.Generic;
using System.Data.Odbc;
using System.Threading.Tasks;

namespace SerialPortListener
{
    // เลขใบสั่งขายของใบส่งของใน local DB : ใช้เป็นรายการให้เลือกในหน้ารายงาน
    // ยอดของรายงานยังมาจาก web app เท่านั้น (SaleOrderReportApi)
    public static class SaleOrderLocal
    {
        // "เลขที่ใบสั่งขาย : ชื่อลูกค้า" ใบใหม่อยู่บน
        public static List<string> LoadChoices(Datalayer dl)
        {
            var choices = new List<string>();
            DeliveryOrderMine.EnsureCompCodeColumn(dl);
            dl.connect();
            try
            {
                using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                {
                    cmd.CommandText = "SELECT sale_no, MAX(customer_name) AS customer_name FROM public.delivery_order " +
                        "WHERE COALESCE(sale_no, '') <> '' GROUP BY sale_no ORDER BY sale_no DESC";
                    using (OdbcDataReader reader = cmd.ExecuteReader())
                        while (reader.Read())
                            choices.Add(SaleOrderReportData.SaleOrderChoice(
                                reader["sale_no"].ToString(), reader["customer_name"].ToString()));
                }
            }
            finally
            {
                dl.close();
            }
            return choices;
        }

        // ใบเก่าที่ดึงมาก่อนโปรแกรมเก็บเลขใบสั่งขาย : ดึงจาก web app มาเติม ; คืนจำนวนใบที่เติม
        // ใช้ Datalayer ของตัวเองและทำงานนอก UI thread หน้าจอจึงไม่ค้างแม้ต่อเว็บไม่ได้
        public static Task<int> FillFromWebAsync()
        {
            return Task.Run(async () =>
            {
                Datalayer dl = new Datalayer();
                DateTime? from = OldestBlankDate(dl);
                if (from == null)
                    return 0;
                return Fill(dl, await SaleOrderReportApi.FetchAsync(dl, from.Value, DateTime.Today, "", ""));
            });
        }

        // web app ผูกใบย้อนหลังให้ 60 วันก่อนเริ่มใช้งาน ใบที่เก่ากว่านี้มากไม่มีเลขให้เติม
        // ไม่จำกัด = ดึงตั้งแต่ใบเก่าที่สุดทุกครั้งที่เปิดโปรแกรม
        private const int FillDays = 120;

        private static DateTime? OldestBlankDate(Datalayer dl)
        {
            DeliveryOrderMine.EnsureCompCodeColumn(dl);
            dl.connect();
            try
            {
                using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                {
                    cmd.CommandText = "SELECT MIN(delivery_date) FROM public.delivery_order " +
                        "WHERE COALESCE(sale_no, '') = '' AND delivery_date BETWEEN CURRENT_DATE - " + FillDays + " AND CURRENT_DATE";
                    object value = cmd.ExecuteScalar();
                    return value == null || value == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(value);
                }
            }
            finally
            {
                dl.close();
            }
        }

        // เติมเฉพาะใบที่มีในเครื่องและยังไม่มีเลข ไม่เพิ่มใบใหม่ ไม่ทับของเดิม
        public static int Fill(Datalayer dl, List<SaleOrderReportItem> items)
        {
            dl.connect();
            try
            {
                var blank = new HashSet<string>();
                using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                {
                    cmd.CommandText = "SELECT doc_no FROM public.delivery_order WHERE COALESCE(sale_no, '') = ''";
                    using (OdbcDataReader reader = cmd.ExecuteReader())
                        while (reader.Read())
                            blank.Add(reader["doc_no"].ToString());
                }

                int filled = 0;
                foreach (SaleOrderReportItem item in items)
                    foreach (SaleOrderReportDo order in item.orders ?? new List<SaleOrderReportDo>())
                    {
                        if (!blank.Contains(order.doc_no))
                            continue;
                        using (OdbcCommand cmd = dl.sqlConn().CreateCommand())
                        {
                            cmd.CommandText = "UPDATE public.delivery_order SET sale_no = ?, sale_item_id = ?, sale_qty = ? " +
                                "WHERE doc_no = ? AND COALESCE(sale_no, '') = ''";
                            cmd.Parameters.AddWithValue("", item.sale_no ?? "");
                            cmd.Parameters.AddWithValue("", item.sale_item_id ?? "");
                            cmd.Parameters.Add("", OdbcType.Numeric).Value = (object)item.sale_qty ?? DBNull.Value;
                            cmd.Parameters.AddWithValue("", order.doc_no);
                            filled += cmd.ExecuteNonQuery();
                        }
                    }
                return filled;
            }
            finally
            {
                dl.close();
            }
        }
    }
}
