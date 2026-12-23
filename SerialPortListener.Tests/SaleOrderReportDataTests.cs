using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SerialPortListener;

namespace SerialPortListener.Tests
{
    [TestClass]
    public class SaleOrderReportDataTests
    {
        private static SaleOrderReportItem Item(int id, string saleNo, string product, decimal? saleQty, params string[] docs)
        {
            var item = new SaleOrderReportItem
            {
                id = id, sale_no = saleNo, product_name = product, sale_qty = saleQty,
                weighed = 40m, remaining = saleQty - 40m, waiting = 1,
                orders = new List<SaleOrderReportDo>()
            };
            foreach (string doc in docs)
                item.orders.Add(new SaleOrderReportDo { doc_no = doc, delivery_date = "2026-12-04", comp_code = "SLC", qty = 50m, weighed = 20m, status = "open" });
            return item;
        }

        [TestMethod]
        public void ToTable_SameStoneTwoItems_KeepsSeparateItemIds()
        {
            DataTable t = SaleOrderReportData.ToTable(new[] {
                Item(1, "SO-001", "หิน 3/4", 500m, "DO-1", "DO-2"),
                Item(2, "SO-001", "หิน 3/4", 200m, "DO-3") });
            Assert.AreEqual(3, t.Rows.Count);
            Assert.AreEqual(1, t.Rows[1]["item_id"]);
            Assert.AreEqual(2, t.Rows[2]["item_id"]);
        }

        [TestMethod]
        public void ToTable_NullQuantities_AreDBNull()
        {
            SaleOrderReportItem item = Item(1, "SO-001", "หิน 3/4", null, "DO-1");
            item.remaining = null;
            item.orders[0].qty = null;
            DataRow row = SaleOrderReportData.ToTable(new[] { item }).Rows[0];
            Assert.AreEqual(DBNull.Value, row["sale_qty"]);
            Assert.AreEqual(DBNull.Value, row["remaining"]);
            Assert.AreEqual(DBNull.Value, row["do_qty"]);
        }

        [TestMethod]
        public void ToTable_CopiesTotalsFromWebWithoutRecalculating()
        {
            SaleOrderReportItem item = Item(7, "SO-001", "หิน 3/4", 500m, "DO-1");
            item.weighed = 123.45m;
            item.remaining = -6.78m;
            item.waiting = 3;
            DataRow row = SaleOrderReportData.ToTable(new[] { item }).Rows[0];
            Assert.AreEqual(123.45m, row["weighed"]);
            Assert.AreEqual(-6.78m, row["remaining"]);
            Assert.AreEqual(3, row["waiting"]);
            Assert.AreEqual(20m, row["do_weighed"]);
        }

        [TestMethod]
        public void ToTable_DeliveryDate_IsDayMonthGregorianYear_EvenInThaiCulture()
        {
            var old = System.Threading.Thread.CurrentThread.CurrentCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            try
            {
                DataRow row = SaleOrderReportData.ToTable(new[] { Item(1, "SO-001", "หิน", 5m, "DO-1") }).Rows[0];
                Assert.AreEqual("04/12/2026", row["do_date"]);
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = old;
            }
        }

        [TestMethod]
        public void ToTable_ItemWithoutOrders_StillShowsItem()
        {
            SaleOrderReportItem item = Item(1, "SO-001", "หิน 3/4", 500m);
            item.orders = null;
            DataTable t = SaleOrderReportData.ToTable(new[] { item });
            Assert.AreEqual(1, t.Rows.Count);
            Assert.AreEqual(DBNull.Value, t.Rows[0]["do_no"]);
        }

        [TestMethod]
        public void ParseSaleQty_AcceptsNumberOrText_RejectsEverythingTheColumnCannotHold()
        {
            Assert.AreEqual(1000m, SaleOrderReportData.ParseSaleQty(1000L));
            Assert.AreEqual(12.5m, SaleOrderReportData.ParseSaleQty(12.5));
            Assert.AreEqual(12.5m, SaleOrderReportData.ParseSaleQty("12.5"));
            Assert.IsNull(SaleOrderReportData.ParseSaleQty(null));
            Assert.IsNull(SaleOrderReportData.ParseSaleQty(""));
            Assert.IsNull(SaleOrderReportData.ParseSaleQty("abc"));
            Assert.IsNull(SaleOrderReportData.ParseSaleQty("10000000")); // numeric(10,3)
        }

        private static readonly string[] Choices =
        {
            "SO2612-000186 : บจก. ทรัพย์ทวีคอนกรีต", "SO2611-000178 : บจก. ทักษิณโดโลไมท์", "SO2611-000123"
        };

        [TestMethod]
        public void MatchSaleOrders_FindsAnywhereIgnoringCase()
        {
            CollectionAssert.AreEqual(new[] { Choices[1], Choices[2] }, SaleOrderReportData.MatchSaleOrders(Choices, "SO2611"));
            CollectionAssert.AreEqual(new[] { Choices[1], Choices[2] }, SaleOrderReportData.MatchSaleOrders(Choices, "so2611"));
            CollectionAssert.AreEqual(new[] { Choices[2] }, SaleOrderReportData.MatchSaleOrders(Choices, " 123 "));
            CollectionAssert.AreEqual(new[] { Choices[1] }, SaleOrderReportData.MatchSaleOrders(Choices, "ทักษิณ"));
            Assert.AreEqual(0, SaleOrderReportData.MatchSaleOrders(Choices, "ไม่มี").Count);
        }

        [TestMethod]
        public void MatchSaleOrders_BlankShowsAll()
        {
            CollectionAssert.AreEqual(Choices, SaleOrderReportData.MatchSaleOrders(Choices, " "));
        }

        [TestMethod]
        public void SaleNoFromChoice_DropsCustomerName()
        {
            Assert.AreEqual("SO2611-000178", SaleOrderReportData.SaleNoFromChoice(Choices[1]));
            Assert.AreEqual("SO2611-000123", SaleOrderReportData.SaleNoFromChoice(" SO2611-000123 "));
            Assert.AreEqual("000123", SaleOrderReportData.SaleNoFromChoice("000123"));
            Assert.AreEqual("", SaleOrderReportData.SaleNoFromChoice(null));
        }

        [TestMethod]
        public void ToTable_StatusText_ComesFromWebOnly()
        {
            SaleOrderReportItem item = Item(1, "SO-001", "หิน 3/4", 500m, "DO-1", "DO-2");
            item.orders[0].status = "cancel";
            item.orders[0].status_text = "ฝ่ายขายยกเลิก แต่ชั่งแล้ว";
            item.orders[1].status_text = null; // web app รุ่นที่ยังไม่ส่งข้อความนี้
            DataTable t = SaleOrderReportData.ToTable(new[] { item });
            Assert.AreEqual("ฝ่ายขายยกเลิก แต่ชั่งแล้ว", t.Rows[0]["do_status"]);
            Assert.AreEqual("", t.Rows[1]["do_status"]);
        }

        private static DataTable DeliveryOrders(params object[][] rows)
        {
            var table = new DataTable();
            table.Columns.Add("doc_no", typeof(string));
            table.Columns.Add("sale_no", typeof(string));
            table.Columns.Add("sale_item_id", typeof(string));
            table.Columns.Add("sale_qty", typeof(decimal));
            SaleOrderReportData.AddTotalColumns(table);
            foreach (object[] row in rows)
                table.Rows.Add(row);
            return table;
        }

        private static SaleOrderReportItem Totals(string saleNo, string itemId, params string[] docs)
        {
            SaleOrderReportItem item = Item(1, saleNo, "หิน 3/4", 500m, docs);
            item.sale_item_id = itemId;
            item.weighed = 120m;
            item.remaining = 380m;
            item.waiting = 3;
            return item;
        }

        [TestMethod]
        public void FillTotals_ByDocNo_FillsBlankSaleNo()
        {
            DataTable table = DeliveryOrders(new object[] { "DO1", null, null, null });
            Assert.AreEqual(0, SaleOrderReportData.FillTotals(table, new[] { Totals("SO1", "7", "DO1") }));
            DataRow row = table.Rows[0];
            Assert.AreEqual("SO1", row["sale_no"]);
            Assert.AreEqual(500m, row["sale_qty"]);
            Assert.AreEqual(120m, row["so_weighed"]);
            Assert.AreEqual(380m, row["so_remaining"]);
        }

        [TestMethod]
        public void FillTotals_DocNotOnWebYet_UsesSameItemOnly()
        {
            DataTable table = DeliveryOrders(
                new object[] { "DO2", "SO1", "7", 500m },
                new object[] { "DO3", "SO1", "8", 90m });
            Assert.AreEqual(1, SaleOrderReportData.FillTotals(table, new[] { Totals("SO1", "7", "DO1") }));
            Assert.AreEqual(380m, table.Rows[0]["so_remaining"]);
            Assert.AreEqual(DBNull.Value, table.Rows[1]["so_remaining"]);
            Assert.AreEqual(90m, table.Rows[1]["sale_qty"]);
        }

        [TestMethod]
        public void FillTotals_UnknownSaleQty_LeavesRemainingBlank()
        {
            SaleOrderReportItem item = Totals("SO1", "7", "DO1");
            item.sale_qty = null;
            item.remaining = null;
            DataTable table = DeliveryOrders(new object[] { "DO1", "SO1", "7", null }, new object[] { "DO9", null, null, null });
            Assert.AreEqual(0, SaleOrderReportData.FillTotals(table, new[] { item }));
            Assert.AreEqual(DBNull.Value, table.Rows[0]["so_remaining"]);
            Assert.AreEqual(120m, table.Rows[0]["so_weighed"]);
            Assert.AreEqual(DBNull.Value, table.Rows[1]["so_weighed"]);
        }

        [TestMethod]
        public void GroupBySaleOrder_OneHeadRowPerItem()
        {
            var table = new DataTable();
            foreach (string name in new[] { "doc_no", "sale_no", "sale_item_id", "customer_name", "product_name", "unit_name", "customer_code", "product_code" })
                table.Columns.Add(name, typeof(string));
            foreach (string name in new[] { "sale_qty", "qty", "qty_tot", "qty_rem" })
                table.Columns.Add(name, typeof(decimal));
            SaleOrderReportData.AddTotalColumns(table);
            table.Rows.Add("DO1", null, null, "ก", "หินฝุ่น", "ตัน", "c1", "p1", null, 10m, 0m, 10m, null, null);
            table.Rows.Add("DO2", "SO2", "a", "ข", "หิน 3/4", "ตัน", "c2", "p2", 500m, 45m, 5m, 40m, 120m, 380m);
            table.Rows.Add("DO3", "SO1", "b", "ค", "หิน 3/8", null, "c3", "p3", 90m, 30m, 0m, 30m, null, null);
            table.Rows.Add("DO4", "SO2", "c", "ข", "หินคลุก", "ตัน", "c2", "p4", 70m, 20m, 0m, 20m, 0m, 70m);
            table.Rows.Add("DO5", "SO2", "a", "ข", "หิน 3/4", "ตัน", "c2", "p2", 500m, 60m, 0m, 60m, 120m, 380m);
            table.Rows.Add("DO6", null, null, "ง", "หินคลุก", "ตัน", "c4", "p4", null, 15m, 0m, 15m, null, null);

            DataTable grouped = SaleOrderReportData.GroupBySaleOrder(table);
            CollectionAssert.AreEqual(new[]
            {
                "1 SO1|90| หิน 3/8 ค", "0 DO3|30|30",
                "1 SO2|500|380 หิน 3/4 ข", "0 DO2|45|40", "0 DO5|60|60",
                "1 SO2|70|70 หินคลุก ข", "0 DO4|20|20",
                "1 ไม่มีเลขใบสั่งขาย|| หินฝุ่น ก", "0 DO1|10|10",
                "1 ไม่มีเลขใบสั่งขาย|| หินคลุก ง", "0 DO6|15|15",
            }, grouped.Rows.Cast<DataRow>().Select(r =>
                r["row_kind"] + " " + r["doc_no"] + "|" + r["qty"] + "|" + r["qty_rem"] +
                ((int)r["row_kind"] == SaleOrderReportData.RowSale ? " " + r["product_name"] + " " + r["customer_name"] : "")).ToArray());
        }
    }
}
