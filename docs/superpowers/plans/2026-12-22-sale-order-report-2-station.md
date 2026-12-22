# ยอดตามใบสั่งขาย ส่วนที่ 2: โปรแกรมตาชั่ง Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** ตาชั่งส่งข้อมูลใบสั่งขายขึ้นเว็บพร้อมรายการชั่ง และพิมพ์รายงานยอดตามใบสั่งขายได้

**Architecture:** local `delivery_order` เก็บ sale fields ไว้ส่งต่อเท่านั้น รายงานเรียก API ของ Django ทุกครั้ง แปลงเป็น `DataTable` ด้วยคลาสที่ test ได้ แล้วแสดงด้วย RDLC

**Tech Stack:** C# 7.3, .NET Framework 4.8, WinForms, ODBC/PostgreSQL 9.5+, Newtonsoft.Json, ReportViewer, MSTest 2.2.10

**Spec:** `docs/superpowers/specs/2026-12-22-sale-order-report-design.md`

**ต้องเสร็จก่อน:** แผนส่วนที่ 1 (Django) ขึ้นเซิร์ฟเวอร์แล้วและยอดตรงกับ k2m

## Global Constraints

- ตาชั่งห้ามรวมยอดเอง ใช้ `weighed`, `remaining`, `waiting` จาก API
- ต่อเว็บไม่ได้: แจ้งเตือนและไม่เปิดรายงาน
- "รายงานตามใบส่งสินค้า" เดิมต้องทำงานเหมือนเดิม
- PostgreSQL 9.5 ไม่มี `ADD COLUMN IF NOT EXISTS`: ใช้ `EnsureColumn()` เดิม
- ไฟล์ .cs ที่มี BOM/CRLF ให้คงรูปแบบเดิม; ไฟล์ใหม่ต้องเพิ่มใน `.csproj`
- ห้าม commit `tools/` ซึ่งเป็นไฟล์ของผู้ใช้
- ทำที่ Blue เท่านั้น Pink เป็นงานถัดไปหลังใช้จริงผ่าน

## Review Focus

- ใบส่งของใน local ที่ดึงก่อนอัปเดตไม่มี sale fields: บันทึกชั่งได้ตามเดิม ส่งค่าว่าง (Task 1)
- `saleItemId` มาเป็นตัวเลขใน JSON: เก็บและส่งต่อได้ ไม่ error (Task 1)
- `sale_qty` หรือ `remaining` เป็น null: รายงานเว้นว่าง ไม่แสดง 0 (Task 2)
- ข้อมูลเกิน 100 item: ต้องดึงครบทุกหน้า (Task 2)
- เลือกวันที่กลับด้าน หรือไม่พบข้อมูล: แจ้งข้อความ ไม่เปิดรายงานเปล่า (Task 3)

ก่อนเริ่ม: `git switch -c feat/sale-order-report`

คำสั่ง build (Git Bash):

```bash
"/c/Program Files (x86)/Microsoft Visual Studio/2019/Community/MSBuild/Current/Bin/MSBuild.exe" SerialPortListener/SerialPortListener.csproj -p:Configuration=Debug -v:m
```

---

### Task 1: เก็บและส่งต่อ sale fields

**Files:**
- Modify: `SerialPortListener/DeliveryOrderMine.cs:84` (`EnsureCompCodeColumn`) และตาราง comment ด้านบน
- Modify: `SerialPortListener/MainForm.cs:134` (`DeliveryOrderApiItem`), `:6801` (`DownloadAndInsertDeliveryOrders`), `:3490` (`UCWeightDelivery`)

**Interfaces:**
- Produces: คอลัมน์ local `sale_no varchar(50)`, `sale_item_id varchar(50)`, `sale_qty numeric(10,3)`
- Produces: payload ของ `uc_weight_delivery` เพิ่ม `sale_no, sale_item_id, sale_qty, product_code, product_name, customer_code, customer_name`

- [ ] **Step 1:** เพิ่ม `EnsureColumn` 3 คอลัมน์ข้างต้นก่อน `compCodeColumnReady = true`
- [ ] **Step 2:** เพิ่ม `string saleNo`, `string saleItemId`, `object saleQty` ใน `DeliveryOrderApiItem` (Json.NET แปลงตัวเลขเป็น string ให้)
- [ ] **Step 3:** เพิ่ม 3 คอลัมน์ท้าย INSERT (รวมเป็น 24 คอลัมน์และ 24 `?`) เพิ่ม parameter ตามลำดับเดียวกันต่อจาก `credit_type`; `saleQty` ที่แปลงไม่ได้เป็น `DBNull.Value`; ตอน conflict ใช้ `COALESCE(NULLIF(EXCLUDED.sale_no, ''), delivery_order.sale_no)` แบบเดียวกันกับ `sale_item_id` และ `COALESCE(EXCLUDED.sale_qty, delivery_order.sale_qty)`
- [ ] **Step 4:** `UCWeightDelivery` อ่านคอลัมน์เพิ่มใน SELECT เดิม ส่งข้อความว่างเป็น `""` และ `sale_qty` เป็น `decimal?` (`null` เมื่อไม่มี)
- [ ] **Step 5:** build คาดว่า 0 error
- [ ] **Step 6: ตรวจกับฐานทดสอบ** (ผู้ใช้กำหนดฐานและเว็บทดสอบ ห้ามใช้ข้อมูลจริง)
  - กดอ้างใบส่งของ: `SELECT doc_no, sale_no, sale_item_id, sale_qty FROM delivery_order WHERE delivery_date = CURRENT_DATE;` มีค่าตรงกับ k2m
  - บันทึกชั่ง 1 รายการ: ใบใน Django มี `sale_order_item`
  - ล้าง 3 ค่านี้ของใบทดสอบหนึ่งใบแล้วบันทึกชั่ง: บันทึกได้ และการผูกใน Django ไม่หาย
- [ ] **Step 7: Commit** `feat: ส่งข้อมูลใบสั่งขายขึ้นเว็บพร้อมรายการชั่ง`

---

### Task 2: ดึงยอดและแปลงเป็นข้อมูลรายงาน

**Files:**
- Create: `SerialPortListener/SaleOrderReportData.cs` (คลาสล้วน ไม่อ้าง Newtonsoft/ODBC), `SerialPortListener/SaleOrderReportApi.cs`
- Create: `SerialPortListener.Tests/SaleOrderReportDataTests.cs`
- Modify: `SerialPortListener/SerialPortListener.csproj`, `SerialPortListener.Tests/SerialPortListener.Tests.csproj` (link `SaleOrderReportData.cs` แบบเดียวกับ `LineTypeTotals.cs`)

**Interfaces:**
- Produces:
  - `class SaleOrderReportItem { int id; string sale_no, sale_item_id, customer_code, customer_name, product_code, product_name, unit_name; decimal? sale_qty; decimal weighed; decimal? remaining; int waiting; List<SaleOrderReportDo> orders; }` ทุกตัวเป็น property ชื่อตรงกับ JSON
  - `class SaleOrderReportDo { string doc_no, delivery_date, comp_code; decimal? qty; decimal weighed; string status; }`
  - `static DataTable SaleOrderReportData.ToTable(IEnumerable<SaleOrderReportItem> items)` 1 แถวต่อใบส่งของ คอลัมน์: `item_id, sale_no, customer_name, product_name, unit_name, sale_qty, weighed, remaining, waiting, do_no, do_date, do_comp, do_qty, do_weighed, do_status`
  - `static Task<List<SaleOrderReportItem>> SaleOrderReportApi.FetchAsync(Datalayer dl, DateTime from, DateTime to, string customerCode, string saleNo)` throw เมื่อ login หรือ API ไม่สำเร็จ

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน**

```csharp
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
    DataRow row = SaleOrderReportData.ToTable(new[] { item }).Rows[0];
    Assert.AreEqual(DBNull.Value, row["sale_qty"]);
    Assert.AreEqual(DBNull.Value, row["remaining"]);
}
```

`Item(int id, string saleNo, string product, decimal? saleQty, params string[] docs)` เป็น helper ใน test

- [ ] **Step 2:** build โปรเจกต์ test คาดว่า FAIL: ไม่มี `SaleOrderReportData`
- [ ] **Step 3:** เขียน `SaleOrderReportData.cs` แสดงวันที่ใบส่งของเป็น `dd/MM/yyyy` ด้วย `InvariantCulture`
- [ ] **Step 4:** รัน test ด้วย Test Explorer หรือ `vstest.console.exe` ของ Visual Studio คาดว่า PASS ทั้งของใหม่และของเดิม
- [ ] **Step 5:** เขียน `SaleOrderReportApi.FetchAsync` login และอ่าน `base_api WHERE id = WebAppApi.Id` แบบเดียวกับ `WeightDeliverySync.PullAsync` เรียก `/saleorder/summary/api/by/comp/` วันที่ `yyyy-MM-dd` แบบ `InvariantCulture` ใช้ `Uri.EscapeDataString` กับค่าที่ผู้ใช้กรอก และตาม `next` จนหมด
- [ ] **Step 6:** build คาดว่า 0 error แล้ว commit `feat: ดึงยอดตามใบสั่งขายจากเว็บ`

---

### Task 3: ปุ่มและรายงาน

**Files:**
- Create: `SerialPortListener/SaleOrderReport.rdlc`, `SerialPortListener/FPrintSaleOrder.cs`, `.Designer.cs`, `.resx` (โครงตาม `FPrintWeightDelivery`)
- Modify: `SerialPortListener/ucReport.Designer.cs` (tabPage17), `SerialPortListener/ucReport.cs`, `SerialPortListener/SerialPortListener.csproj`

**Interfaces:**
- Consumes: `SaleOrderReportApi.FetchAsync`, `SaleOrderReportData.ToTable`
- Produces: `FPrintSaleOrder(ReportDataSource rs)`; data source `SaleOrderDataSet`; parameters `PMainComp, PDateFrom, PDateTo`

- [ ] **Step 1: หน้าจอ** ใน tabPage17 เพิ่มป้าย "ใบสั่งขาย:" ที่ (131, 149), `tbDOSaleNo` ที่ (218, 146) กว้าง 346 และปุ่ม `btPrintSaleOrder` "พิมพ์ตามใบสั่งขาย" ที่ (430, 219) ขนาด 190×36 รูปและฟอนต์เดียวกับ `btPrintDO`; ช่องใบสั่งขายใช้กับปุ่มใหม่เท่านั้น
- [ ] **Step 2: RDLC** A4 แนวตั้ง หัวรายงาน "รายงานยอดตามใบสั่งขาย" และช่วงวันที่ กลุ่ม `sale_no` → กลุ่ม `item_id` → แถวใบส่งของ ค่าระดับ item (`sale_qty, weighed, remaining, waiting`) ใช้ `First()` ในหัวกลุ่ม `item_id` ห้ามใช้ `Sum()`; ตัวเลข `N2`; คงเหลือติดลบสีแดง; แถวใบส่งของแสดง `do_no, do_date, do_comp, do_qty, do_weighed`; หัวตารางซ้ำทุกหน้า ท้ายรายงานเขียน "ยอดชั่งแล้วรวมทุกวันและทุกเหมืองของรายการนั้น ใบส่งของเก่าที่ยังไม่ผูกกับใบสั่งขายไม่ถูกนับ คงเหลือของใบสั่งขายเก่าจึงอาจสูงกว่าจริง"
- [ ] **Step 3: `btPrintSaleOrder_Click`** (async) ปิดปุ่มระหว่างทำงานและเปิดใน `finally`
  - วันเริ่มมากกว่าวันสิ้นสุด: "วันที่เริ่มต้นต้องไม่มากกว่าวันที่สิ้นสุด"
  - throw: "ไม่สามารถดึงยอดใบสั่งขายจากเว็บได้ จึงไม่เปิดรายงาน" ตามด้วยสาเหตุ
  - ไม่มี item: "ไม่พบใบสั่งขายในช่วงวันที่นี้"
  - มีข้อมูล: ตั้ง `WeightTempReport.DateFrom/DateTo` แล้วเปิด `FPrintSaleOrder`
- [ ] **Step 4:** build คาดว่า 0 error และ `SaleOrderReport.rdlc` เป็น `EmbeddedResource`
- [ ] **Step 5: ตรวจในโปรแกรมจริง**
  - ใบสั่งขายเดียวกัน: ยอดบนเว็บ ในโปรแกรมตาชั่ง และหน้า k2m ตรงกัน
  - ใบที่มีหินชนิดเดียวกัน 2 แถวแสดง 2 แถว ยอดไม่ปน
  - ข้อมูลหลายหน้า: หัวตารางซ้ำ ไม่มีหน้าว่าง
  - ปิดเน็ต: แจ้งเตือนและไม่เปิดรายงาน
  - ค้นหาที่ไม่มีข้อมูล และเลือกวันที่กลับด้าน: ได้ข้อความตาม Step 3
  - "รายงานตามใบส่งสินค้า" เดิมยังพิมพ์ได้
- [ ] **Step 6: Commit** `feat: รายงานยอดตามใบสั่งขาย`
