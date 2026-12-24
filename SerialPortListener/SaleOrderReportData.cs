using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace SerialPortListener
{
    // item ของใบสั่งขายจาก Django GET /saleorder/summary/api/by/comp/ ; ชื่อ property = ชื่อ key ใน JSON
    // weighed / remaining / waiting คำนวณที่ Django ที่เดียว (weightapp/sale_order.py) ตาชั่งห้ามรวมเอง
    // เพราะ local DB มีเฉพาะใบส่งของของวันที่เคยดึงและของเหมืองตัวเอง
    public class SaleOrderReportItem
    {
        public int id { get; set; }
        public string sale_no { get; set; }
        public string sale_item_id { get; set; }
        public string customer_code { get; set; }
        public string customer_name { get; set; }
        public string product_code { get; set; }
        public string product_name { get; set; }
        public string unit_name { get; set; }
        public decimal? sale_qty { get; set; }
        public decimal weighed { get; set; }
        public decimal? remaining { get; set; }
        public int waiting { get; set; }
        public List<SaleOrderReportDo> orders { get; set; }
    }

    // ใบส่งของใน item
    public class SaleOrderReportDo
    {
        public string doc_no { get; set; }
        public string delivery_date { get; set; }
        public string comp_code { get; set; }
        public decimal? qty { get; set; }
        public decimal weighed { get; set; }
        public decimal? remaining { get; set; } // ว่าง = ใบยกเลิก / ไม่รู้จำนวน
        public string status { get; set; }
        public string status_text { get; set; } // ข้อความที่แสดง ; ว่าง = ใบปกติ
    }

    // ลูกค้าหนึ่งรายในหน้าเลือกใบส่งของ
    public class OrderCustomer
    {
        public string Key, Code, Name;
        public int Count;      // จำนวนใบส่งของ
        public bool Missing;   // ไม่พบรหัสลูกค้าในเครื่องนี้
    }

    public static class SaleOrderReportData
    {
        private const decimal MaxQty = 10000000m; // delivery_order.sale_qty = numeric(10,3)

        // 1 แถวต่อใบส่งของ ; ค่าระดับ item ซ้ำทุกแถว รายงานจึงต้องใช้ First() ไม่ใช่ Sum()
        public static DataTable ToTable(IEnumerable<SaleOrderReportItem> items)
        {
            var table = new DataTable("SaleOrderDataSet");
            table.Columns.Add("item_id", typeof(int));
            table.Columns.Add("sale_no", typeof(string));
            table.Columns.Add("customer_name", typeof(string));
            table.Columns.Add("product_name", typeof(string));
            table.Columns.Add("unit_name", typeof(string));
            table.Columns.Add("sale_qty", typeof(decimal));
            table.Columns.Add("weighed", typeof(decimal));
            table.Columns.Add("remaining", typeof(decimal));
            table.Columns.Add("waiting", typeof(int));
            table.Columns.Add("do_no", typeof(string));
            table.Columns.Add("do_date", typeof(string));
            table.Columns.Add("do_comp", typeof(string));
            table.Columns.Add("do_qty", typeof(decimal));
            table.Columns.Add("do_weighed", typeof(decimal));
            table.Columns.Add("do_remaining", typeof(decimal));
            table.Columns.Add("do_status", typeof(string));

            foreach (SaleOrderReportItem item in items)
            {
                if (item.orders == null || item.orders.Count == 0)
                {
                    AddRow(table, item, null);
                    continue;
                }
                foreach (SaleOrderReportDo order in item.orders)
                    AddRow(table, item, order);
            }
            return table;
        }

        private static void AddRow(DataTable table, SaleOrderReportItem item, SaleOrderReportDo order)
        {
            table.Rows.Add(
                item.id, item.sale_no, item.customer_name, item.product_name, item.unit_name,
                Db(item.sale_qty), item.weighed, Db(item.remaining), item.waiting,
                order == null ? DBNull.Value : (object)order.doc_no,
                order == null ? DBNull.Value : (object)ShowDate(order.delivery_date),
                order == null ? DBNull.Value : (object)order.comp_code,
                order == null ? DBNull.Value : Db(order.qty),
                order == null ? DBNull.Value : (object)order.weighed,
                order == null ? DBNull.Value : Db(order.remaining),
                order == null ? DBNull.Value : (object)(order.status_text ?? ""));
        }

        // หน้าเลือกใบส่งของ : ยอดของใบสั่งขายที่ใบส่งของแต่ละแถวอ้างถึง
        public static void AddTotalColumns(DataTable table)
        {
            table.Columns.Add("so_weighed", typeof(decimal));
            table.Columns.Add("so_remaining", typeof(decimal));
        }

        // คืนจำนวนใบที่มีเลขใบสั่งขายแต่เว็บยังไม่มียอด
        public static int FillTotals(DataTable table, IEnumerable<SaleOrderReportItem> items)
        {
            var byDoc = new Dictionary<string, SaleOrderReportItem>();
            var byItem = new Dictionary<string, SaleOrderReportItem>();
            foreach (SaleOrderReportItem item in items)
            {
                byItem[item.sale_no + "|" + item.sale_item_id] = item;
                foreach (SaleOrderReportDo order in item.orders ?? new List<SaleOrderReportDo>())
                    byDoc[order.doc_no] = item;
            }

            int missing = 0;
            foreach (DataRow row in table.Rows)
            {
                // ใบที่เพิ่งดึงเข้าเครื่อง เว็บอาจยังไม่มี : ใช้ยอดจากใบอื่นของ item เดียวกัน
                SaleOrderReportItem item;
                if (!byDoc.TryGetValue(row["doc_no"].ToString(), out item) &&
                    !byItem.TryGetValue(row["sale_no"] + "|" + row["sale_item_id"], out item))
                {
                    if (row["sale_no"].ToString() != "")
                        missing++;
                    continue;
                }
                row["sale_no"] = item.sale_no;
                row["sale_item_id"] = item.sale_item_id;
                row["sale_qty"] = Db(item.sale_qty);
                row["so_weighed"] = item.weighed;
                row["so_remaining"] = Db(item.remaining);
            }
            return missing;
        }

        // หน้าเลือกใบส่งของ : เลือกลูกค้าก่อน แล้วเลือกใบของลูกค้านั้น
        // customer_key = รหัสลูกค้า (ไม่มีรหัสใช้ชื่อ) ; trips = เที่ยวที่เหลือ รับเอง / ส่งให้ รวมช่องเดียว
        public static void AddOrderListColumns(DataTable table)
        {
            table.Columns.Add("customer_key", typeof(string));
            table.Columns.Add("trips", typeof(string));
            foreach (DataRow row in table.Rows)
            {
                string code = row["customer_code"].ToString().Trim();
                row["customer_key"] = code != "" ? "c" + code : "n" + row["customer_name"].ToString().Trim();

                var trips = new List<string>();
                foreach (var kind in new[] { new[] { "รับเอง", "car_customer_rem" }, new[] { "ส่งให้", "car_company_rem" } })
                    if (row[kind[1]] != DBNull.Value && Convert.ToDecimal(row[kind[1]]) != 0)
                        trips.Add(kind[0] + " " + Convert.ToDecimal(row[kind[1]]).ToString("#,##0"));
                row["trips"] = trips.Count == 0 ? "-" : string.Join(", ", trips);
            }
        }

        public static List<OrderCustomer> CustomersOf(DataTable orders)
        {
            return orders.Rows.Cast<DataRow>()
                .GroupBy(r => r["customer_key"].ToString())
                .Select(g => new OrderCustomer
                {
                    Key = g.Key,
                    Code = g.First()["customer_code"].ToString().Trim(),
                    Name = g.First()["customer_name"].ToString().Trim(),
                    Count = g.Count(),
                    Missing = Convert.ToInt32(g.First()["has_customer"]) == 0,
                })
                .OrderBy(c => c.Name, StringComparer.CurrentCulture).ThenBy(c => c.Key, StringComparer.Ordinal)
                .ToList();
        }

        // ค้นจากชื่อหรือรหัส (ไม่ต้องพิมพ์ขีด) ; หลายคำต้องพบทุกคำ ; ว่าง = ทั้งหมด
        public static List<OrderCustomer> MatchCustomers(IEnumerable<OrderCustomer> customers, string text)
        {
            string[] words = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return customers.Where(c =>
            {
                string all = c.Name + "\n" + c.Code + "\n" + c.Code.Replace("-", "");
                return words.All(w => all.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();
        }

        public static DataView OrdersOf(DataTable orders, OrderCustomer customer)
        {
            return new DataView(orders)
            {
                RowFilter = "customer_key = '" + (customer == null ? "" : customer.Key.Replace("'", "''")) + "'",
            };
        }

        private static object Db(decimal? value)
        {
            return value.HasValue ? (object)value.Value : DBNull.Value;
        }

        // "2026-12-04" -> "04/12/2026" ; รูปแบบอื่นแสดงตามที่ได้มา
        private static string ShowDate(string iso)
        {
            DateTime date;
            return DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                ? date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                : iso;
        }

        // ตัวเลือกในช่องใบสั่งขาย = "เลขที่ใบสั่งขาย : ชื่อลูกค้า"
        private const string ChoiceSeparator = " : ";

        public static string SaleOrderChoice(string saleNo, string customerName)
        {
            return string.IsNullOrWhiteSpace(customerName) ? saleNo : saleNo + ChoiceSeparator + customerName.Trim();
        }

        // ค้นได้ทุกตำแหน่ง ไม่สนตัวพิมพ์ ; ว่าง = ทั้งหมด
        public static List<string> MatchSaleOrders(IEnumerable<string> choices, string text)
        {
            string key = (text ?? "").Trim();
            var found = new List<string>();
            foreach (string choice in choices)
                if (choice.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    found.Add(choice);
            return found;
        }

        // ตัดชื่อลูกค้าออก ; พิมพ์เลขเองบางส่วนก็ใช้ค้นได้เหมือนเดิม
        public static string SaleNoFromChoice(string text)
        {
            string value = text ?? "";
            int end = value.IndexOf(ChoiceSeparator, StringComparison.Ordinal);
            return (end < 0 ? value : value.Substring(0, end)).Trim();
        }

        // k2m saleQty (ตัวเลขหรือข้อความ) ; ว่าง / ไม่ใช่ตัวเลข / เกินขนาดคอลัมน์ คืน null ไม่ให้การดึงใบส่งของหยุด
        public static decimal? ParseSaleQty(object value)
        {
            decimal qty;
            if (!decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out qty))
                return null;
            qty = Math.Round(qty, 3);
            return Math.Abs(qty) < MaxQty ? qty : (decimal?)null;
        }
    }
}
