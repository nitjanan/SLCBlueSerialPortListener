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
        public string status { get; set; }
        public string status_text { get; set; } // ข้อความที่แสดง ; ว่าง = ใบปกติ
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
                order == null ? DBNull.Value : (object)(order.status_text ?? ""));
        }

        // หน้าเลือกใบส่งของ : ยอดของใบสั่งขายที่ใบส่งของแต่ละแถวอ้างถึง
        public static void AddTotalColumns(DataTable table)
        {
            table.Columns.Add("so_weighed", typeof(decimal));
            table.Columns.Add("so_remaining", typeof(decimal));
            table.Columns.Add("so_waiting", typeof(int));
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
                row["so_waiting"] = item.waiting;
            }
            return missing;
        }

        // ชนิดแถวของหน้าเลือกใบส่งของ (คอลัมน์ row_kind)
        public const int RowOrder = 0, RowSale = 1;

        // จัดกลุ่มตามรายการของใบสั่งขาย : แถวใบสั่งขาย + หิน + ลูกค้าพร้อมยอด -> ใบส่งของ ; ใบที่ไม่มีเลขอยู่ท้ายสุด
        // แถวใบสั่งขายใช้คอลัมน์ qty / qty_tot / qty_rem ร่วมกับใบส่งของ ตัวเลขจึงอยู่ตรงกัน
        public static DataTable GroupBySaleOrder(DataTable orders)
        {
            DataTable grouped = orders.Clone();
            grouped.Columns.Add("row_kind", typeof(int));

            var items = orders.Rows.Cast<DataRow>()
                .GroupBy(r => r["sale_no"].ToString())
                .OrderBy(g => g.Key == "").ThenBy(g => g.Key, StringComparer.Ordinal)
                .SelectMany(sale => sale.GroupBy(r => sale.Key == "" ? "" : r["sale_item_id"].ToString()));
            foreach (var item in items)
            {
                DataRow first = item.First();
                DataRow head = grouped.NewRow();
                head["row_kind"] = RowSale;
                head["doc_no"] = "ไม่มีเลขใบสั่งขาย";
                if (first["sale_no"].ToString() != "")
                {
                    string unit = first["unit_name"].ToString();
                    // ลูกค้าอยู่ท้าย : ที่ไม่พอจะถูกตัดก่อน และดูได้จากแถวใบส่งของ
                    head["doc_no"] = first["sale_no"] + "   " + first["product_name"] +
                        (unit == "" ? "" : " (" + unit + ")") + "   " + first["customer_name"];
                    head["qty"] = first["sale_qty"];
                    head["qty_tot"] = first["so_weighed"];
                    head["qty_rem"] = first["so_remaining"];
                    head["so_waiting"] = first["so_waiting"];
                }
                grouped.Rows.Add(head);

                foreach (DataRow order in item)
                {
                    DataRow row = grouped.Rows.Add(order.ItemArray);
                    row["row_kind"] = RowOrder;
                    row["so_waiting"] = DBNull.Value; // ยอดของใบสั่งขาย แสดงที่แถวใบสั่งขายที่เดียว
                }
            }
            return grouped;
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
