using System;
using System.Collections.Generic;
using System.Data;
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
    }
}
