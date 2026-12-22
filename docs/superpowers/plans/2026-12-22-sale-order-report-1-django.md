# ยอดตามใบสั่งขาย ส่วนที่ 1: Django Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Django เก็บ item ของใบสั่งขาย ผูกใบส่งของ คำนวณยอด แสดงบนเว็บ/Excel และมี API ให้ตาชั่ง

**Architecture:** `sale_order.py` เป็นที่เดียวที่สร้าง item และคำนวณยอด ตัวดึง k2m, `uc_weight_delivery`, หน้าเว็บ และ API เรียกใช้ร่วมกัน งานผูกใบเก่าอยู่ใน `sale_order_backfill.py` และถูกเรียกท้าย `get_api_delivery_order_3_30am()`

**Tech Stack:** Django 3.2, DRF, MySQL, openpyxl (มีอยู่แล้วทั้งหมด)

**Spec:** `SLCBlueSerialPortListener/docs/superpowers/specs/2026-12-22-sale-order-report-design.md`

**Repo:** `C:\Users\Userpc\Documents\DjangoProject\djangoweight` (path ทุกตัวในแผนนี้นับจากที่นี่)

## Global Constraints

- แยก item ด้วย unique (`sale_no`, `sale_item_id`) ห้ามรวมหรือจับคู่ด้วย `product_code`
- ชั่งแล้ว = ผลรวม `DeliveryOrder.qty_tot` ของ item ทุกวันทุกเหมือง; คงเหลือ = `sale_qty` − ชั่งแล้ว (ติดลบได้)
- รอยอดชั่ง = จำนวนใบสถานะ `open` ที่ `qty_tot` ว่างหรือ 0
- ใบเก่าเติมเฉพาะ `sale_order_item` ห้ามทับข้อมูลอื่น ห้ามสร้างใบส่งของใหม่
- ย้อนหลังไม่เกิน 7 วันต่อรอบ และไม่เกิน 60 วันก่อนวันเปิดใช้
- ไม่แสดงราคา/ส่วนลด/ค่าขนส่ง
- `weight/settings.py` มีการแก้ที่ยังไม่ commit ของผู้ใช้: ห้าม commit, ห้ามย้อน
- ห้าม log token หรือ response ของ login
- รัน `migrate` เฉพาะฐานข้อมูลที่ผู้ใช้อนุญาต; test ใช้ฐาน `test_*` ที่ Django สร้างเอง

## Review Focus

- `saleItemId` มาเป็นตัวเลขจาก k2m แต่เป็นข้อความจากตาชั่ง: ต้องเป็น item เดียวกัน (Task 1)
- `saleNo` หรือ `saleItemId` ว่าง/มีแต่ช่องว่าง: ใบส่งของบันทึกได้ตามเดิมโดยไม่ผูก (Task 1, 2)
- `saleQty` ว่างหรือไม่ใช่ตัวเลข: ไม่ error และแสดงคงเหลือเป็นว่าง ไม่ใช่ติดลบ (Task 1, 4)
- ตาชั่งเวอร์ชันเก่าไม่ส่ง sale fields หลังผูกแล้ว: การผูกเดิมต้องไม่หาย (Task 2)
- k2m ล่มกลางการดึงย้อนหลัง: วันนั้นต้องถูกลองใหม่ ไม่ถูกจำว่าเสร็จ (Task 3)

## ไฟล์

| ไฟล์ | หน้าที่ |
|---|---|
| `weightapp/models.py` | `SaleOrderItem`, `SaleOrderBackfillDay`, FK ใน `DeliveryOrder` |
| `weightapp/sale_order.py` (ใหม่) | สร้าง/ผูก item และคำนวณยอด ใช้เฉพาะ models |
| `weightapp/sale_order_backfill.py` (ใหม่) | ผูกใบเก่าจาก k2m |
| `weightapp/views_sale_order.py` (ใหม่) | API, หน้าเว็บ, Excel |
| `weightapp/views.py` | เรียกใช้จากจุดเดิม 3 จุด |
| `weightapp/tests_sale_order.py` (ใหม่) | test ทั้งหมดของงานนี้ |

คำสั่ง test ทุก task: `venv/Scripts/python.exe manage.py test weightapp.tests_sale_order -v 2`

ก่อนเริ่ม: `git switch -c feat/sale-order-report`

---

### Task 1: ตารางและการสร้าง item

**Files:**
- Modify: `weightapp/models.py` (ก่อนและใน `class DeliveryOrder`, บรรทัด 1334), `weightapp/admin.py`
- Create: `weightapp/sale_order.py`, `weightapp/tests_sale_order.py`, migration ถัดจาก `0325`

**Interfaces:**
- Produces:
  - `SaleOrderItem(sale_no, sale_item_id, sale_qty, product_code, product_name, unit_name, customer_code, customer_name)` `db_table='sale_order_item'`
  - `SaleOrderBackfillDay(delivery_date unique, created_at auto_now_add)` `db_table='sale_order_backfill_day'`
  - `DeliveryOrder.sale_order_item`: FK, `null=True, blank=True, on_delete=PROTECT, related_name='delivery_orders'`
  - `upsert_sale_item(sale_no, sale_item_id, sale_qty=None, **details) -> SaleOrderItem | None`
    `details` รับ `product_code, product_name, unit_name, customer_code, customer_name`
  - `sale_item_from_k2m(row: dict) -> SaleOrderItem | None` อ่าน `saleNo, saleItemId, saleQty, productCode, productName, unitName, customerCode, customerName`

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน**

```python
class SaleItemUpsertTests(TestCase):
    def test_same_stone_two_rows_are_two_items(self):
        a = upsert_sale_item('SO-001', 101, 500, product_code='01ST')
        b = upsert_sale_item('SO-001', 105, 200, product_code='01ST')
        self.assertNotEqual(a.pk, b.pk)

    def test_number_and_text_id_are_same_item(self):
        a = upsert_sale_item('SO-001', 101, 500)
        b = upsert_sale_item(' SO-001 ', '101', '500')
        self.assertEqual(a.pk, b.pk)
        self.assertEqual(SaleOrderItem.objects.count(), 1)

    def test_same_item_id_in_other_order_is_other_item(self):
        a = upsert_sale_item('SO-001', 101, 500)
        b = upsert_sale_item('SO-002', 101, 900)
        self.assertNotEqual(a.pk, b.pk)

    def test_missing_key_returns_none(self):
        for no, item in ((None, 101), ('  ', 101), ('SO-001', None), ('SO-001', ' ')):
            self.assertIsNone(upsert_sale_item(no, item, 500))
        self.assertEqual(SaleOrderItem.objects.count(), 0)

    def test_existing_values_kept_and_blanks_filled(self):
        upsert_sale_item('SO-001', 101, 'abc', product_code='01ST')
        self.assertIsNone(SaleOrderItem.objects.get().sale_qty)
        upsert_sale_item('SO-001', 101, 500, product_code='99ST', customer_name='ลูกค้า ก')
        item = SaleOrderItem.objects.get()
        self.assertEqual(item.sale_qty, Decimal('500'))
        self.assertEqual(item.product_code, '01ST')
        self.assertEqual(item.customer_name, 'ลูกค้า ก')
```

- [ ] **Step 2: รัน test** คาดว่า FAIL: import `SaleOrderItem` / `sale_order` ไม่ได้
- [ ] **Step 3: เพิ่ม models** `sale_no` CharField(50), `sale_item_id` CharField(50), `sale_qty` Decimal(10,3) ว่างได้, รหัส CharField(20), ชื่อ CharField(255), `unit_name` CharField(20) ว่างได้ และ `UniqueConstraint(fields=['sale_no','sale_item_id'], name='uniq_sale_order_item')` ลงทะเบียน `SaleOrderItem` ใน admin
- [ ] **Step 4: เขียน `sale_order.py`** ตัดช่องว่างทุกค่า, `sale_item_id` เป็น `str`, จำนวนที่แปลงไม่ได้หรือไม่ finite เป็น `None`, ใช้ `get_or_create` แล้วเติมเฉพาะช่องที่ว่าง
- [ ] **Step 5: `venv/Scripts/python.exe manage.py makemigrations weightapp -n sale_order_item`** ตรวจว่า migration มีเฉพาะ 2 ตารางใหม่และ FK 1 ตัว
- [ ] **Step 6: รัน test** คาดว่า PASS 5 ข้อ
- [ ] **Step 7: Commit** `git add weightapp/models.py weightapp/admin.py weightapp/sale_order.py weightapp/tests_sale_order.py weightapp/migrations/0326_sale_order_item.py` ข้อความ `feat: เพิ่มตาราง sale_order_item และผูกกับ delivery_order`

---

### Task 2: รับข้อมูลจาก k2m และตาชั่ง

**Files:**
- Modify: `weightapp/views.py` ใน `insertDeliveryFromApiK2M` (273) และ `uc_weight_delivery` (10334), ตาราง comment เหนือบรรทัด 273
- Test: `weightapp/tests_sale_order.py`

**Interfaces:**
- Consumes: `upsert_sale_item`, `sale_item_from_k2m`
- Produces: payload ที่ `POST /api/uc_weight_delivery/` รับเพิ่ม (ไม่บังคับ): `sale_no, sale_item_id, sale_qty, product_code, product_name, customer_code, customer_name`

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน** ใช้รูปแบบ mock ของ `K2MDeliveryOrderByAffTests` และ payload ของ `UCWeightDeliveryTests` ใน `tests.py`

| test | ยืนยัน |
|---|---|
| `test_k2m_insert_links_item` | ใบใหม่มี `sale_order_item.sale_item_id == '101'` |
| `test_k2m_update_links_existing_do` | ใบที่มีอยู่และยังไม่ผูก ถูกผูก และ `DeliveryOrder` ยังมี 1 แถว |
| `test_k2m_twice_no_duplicates` | ดึงซ้ำ: `SaleOrderItem` 1 แถว, `DeliveryOrder` 1 แถว |
| `test_k2m_without_sale_fields_still_inserts` | บันทึกได้, `sale_order_item is None`, ผลมี `Error=0` |
| `test_station_payload_links_item` | ผูกแล้ว และ `qty_tot == Decimal('10.5')` |
| `test_old_station_keeps_link` | ส่งครั้งที่สองโดยไม่มี sale fields: ยังผูก item เดิม |

- [ ] **Step 2: รัน test** คาดว่า FAIL เพราะ `sale_order_item` เป็น `None`; ข้อที่ไม่มี sale fields ผ่านอยู่แล้ว
- [ ] **Step 3: แก้ `insertDeliveryFromApiK2M`** สาขา update: `existing_do.sale_order_item = sale_item_from_k2m(row) or existing_do.sale_order_item`; สาขา create ส่ง `sale_order_item=sale_item_from_k2m(row)`
- [ ] **Step 4: แก้ `uc_weight_delivery`** หลัง `uc_delivery_order(data)` ภายใน `transaction.atomic()` ถ้า `upsert_sale_item(...)` ได้ item ให้ `DeliveryOrder.objects.filter(pk=delivery_order.pk).update(sale_order_item=item, v_stamp=django_timezone.now())`
- [ ] **Step 5: รัน test ชุดนี้และชุดเดิม** `venv/Scripts/python.exe manage.py test weightapp.tests_sale_order weightapp.tests.UCWeightDeliveryTests weightapp.tests.K2MDeliveryOrderByAffTests weightapp.tests.UpdateWeightDeliveryAndDeliveryOrderTests` คาดว่า PASS ทั้งหมด
- [ ] **Step 6: Commit** `feat: ผูกใบส่งของกับใบสั่งขายจาก k2m และตาชั่ง`

---

### Task 3: ผูกใบเก่าในรอบ 03:30

**Files:**
- Create: `weightapp/sale_order_backfill.py`
- Modify: `weightapp/views.py:243` `get_api_delivery_order_3_30am` และแยก `k2m_mines_by_aff()` จาก `insertDeliveryFromApiK2M`
- Test: `weightapp/tests_sale_order.py`

**Interfaces:**
- Consumes: `sale_item_from_k2m`, `resolve_k2m_mine_code(mine_code, aff_mines)`, `get_k2m_api_url()`, `get_k2m_api_token()`
- Produces:
  - `views.k2m_mines_by_aff() -> dict[str, list[str]]`
  - `link_day(delivery_date: date) -> bool` คืน `True` เมื่อดึงครบทุกหน้าทุกบริษัท
  - `backfill(previous_day: date) -> str` คืน `"BackfillDays=<สำเร็จ>, BackfillError=<ไม่สำเร็จ>"`
  - ค่าคงที่ `MAX_DAYS_PER_RUN = 7`, `DAYS_BEFORE_START = 60`

กติกาเลือกวัน: วันเริ่มใช้ = วันที่ของ `created_at` แรกสุดใน `SaleOrderBackfillDay` หรือวันนี้ถ้ายังไม่มีแถว เลือก `delivery_date` ที่มี `DeliveryOrder` ยังไม่ผูก, อยู่ก่อน `previous_day`, ไม่เก่ากว่าวันเริ่มใช้ลบ 60 วัน และไม่มีใน `SaleOrderBackfillDay` เรียงใหม่ไปเก่า เอา 7 วัน บันทึก `SaleOrderBackfillDay` เฉพาะวันที่ `link_day` คืน `True` ถ้าไม่สำเร็จให้หยุดรอบนั้น (k2m น่าจะล่ม)

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน**

| test | ยืนยัน |
|---|---|
| `test_link_day_only_sets_item` | ผูกแล้ว แต่ `customer_name`, `site_id`, `qty`, `status` ของใบเดิมไม่เปลี่ยน แม้ k2m ส่งค่าอื่น |
| `test_link_day_does_not_create_do` | ใบที่ไม่มีใน Django ไม่ถูกสร้าง และไม่สร้าง item ที่ไม่มีใบส่งของ |
| `test_backfill_newest_seven_days` | มี 10 วันค้าง: รอบแรกทำ 7 วันใหม่สุด รอบสองทำ 3 วันที่เหลือ |
| `test_backfill_skips_older_than_60_days` | วันที่เก่า 61 วันไม่ถูกเรียก |
| `test_backfill_day_without_sale_fields_not_retried` | k2m ไม่มี `saleItemId`: รอบสองไม่เรียกวันนั้นอีก |
| `test_backfill_failure_is_retried` | `requests.get` throw: ไม่มี `SaleOrderBackfillDay`, รอบถัดไปสำเร็จ |
| `test_330_view_runs_yesterday_then_backfill` | response มีทั้ง `Insert=` และ `BackfillDays=` และเมื่อ `backfill` throw ยังตอบ 200 พร้อมผลของเมื่อวาน |

- [ ] **Step 2: รัน test** คาดว่า FAIL: ไม่มี module
- [ ] **Step 3: แยก `k2m_mines_by_aff()`** ย้าย query เดิมโดยไม่เปลี่ยนผล
- [ ] **Step 4: เขียน `sale_order_backfill.py`** จับคู่ใบด้วย `doc_no` + `comp_code` + `delivery_date` ผูกด้วย `.update(sale_order_item=...)` import จาก `views` ภายในฟังก์ชันเพื่อเลี่ยง circular import
- [ ] **Step 5: ต่อท้าย `get_api_delivery_order_3_30am()`** ดึงเมื่อวานก่อนเสมอ ครอบ `backfill` ด้วย `try/except` + `logger.exception`
- [ ] **Step 6: รัน test ชุดนี้และ `weightapp.tests.K2MDeliveryOrderByAffTests`** คาดว่า PASS
- [ ] **Step 7: Commit** `feat: ทยอยผูกใบส่งของเก่ากับใบสั่งขายในรอบ 03:30`

---

### Task 4: คำนวณยอดและ API ของตาชั่ง

**Files:**
- Modify: `weightapp/sale_order.py`, `weightapp/urls.py` (ถัดจาก `deliveryorder/api/by/comp/`)
- Create: `weightapp/views_sale_order.py`
- Test: `weightapp/tests_sale_order.py`

**Interfaces:**
- Produces: `sale_order_summary(company_codes, date_from, date_to, customer_code='', sale_no='') -> list[dict]`
  - เลือก item ที่มีใบของ `company_codes` ในช่วงวันที่ (รวมวันแรกและวันสุดท้าย) เรียง `sale_no`, `id`
  - `customer_code` ตรงทั้งคำ, `sale_no` ค้นบางส่วน
  - key ของ item: `id, sale_no, sale_item_id, customer_code, customer_name, product_code, product_name, unit_name, sale_qty, weighed, remaining, waiting, orders`
  - key ของ `orders` (ทุกวันทุกเหมือง เรียง `delivery_date`, `doc_no`): `doc_no, delivery_date, comp_code, qty, weighed, status`
  - `remaining` เป็น `None` เมื่อ `sale_qty` เป็น `None`
- Produces: `GET /saleorder/summary/api/by/comp/?comp_code=&date_from=&date_to=&customer_code=&sale_no=&page=` name `saleOrderSummaryByComp`, `IsAuthenticated`, `SmallResultsSetPagination` ตอบ `{count,next,previous,results}` ขาด `comp_code` หรือวันที่ผิด/กลับด้านตอบ 400

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน**

```python
def test_totals_match_k2m_screen(self):
    # หิน 3/8 สั่ง 800; ใบชั่งแล้ว 200.00 + 146.89 และใบ open ที่ยังไม่ชั่ง 1 ใบ
    row = sale_order_summary(['MINE_A'], date(2026, 12, 1), date(2026, 12, 31))[0]
    self.assertEqual(row['weighed'], Decimal('346.89'))
    self.assertEqual(row['remaining'], Decimal('453.11'))
    self.assertEqual(row['waiting'], 1)
```

| test | ยืนยัน |
|---|---|
| `test_total_includes_other_days_and_mines` | กรอง 1 วัน 1 เหมือง แต่ `weighed` รวมทุกใบของ item |
| `test_item_of_other_company_hidden` | item ที่ไม่มีใบของบริษัทที่ขอไม่แสดง |
| `test_same_stone_rows_not_merged` | หินเดียวกัน 2 item ได้ 2 แถว ยอดไม่ปน |
| `test_over_weighed_is_negative` | สั่ง 100 ชั่ง 120: `remaining == -20` |
| `test_missing_sale_qty` | `remaining is None` |
| `test_cancelled_do_not_waiting` | ใบ `cancel` ที่ไม่มียอดไม่นับใน `waiting` |
| `test_cancelled_weight_excluded` | ส่ง `uc_weight_delivery` แล้วยกเลิกรายการ: `weighed == 0` |
| `test_unit_q_uses_weight_q` | หน่วยคิว: ยอดมาจาก `weight_q` |
| `test_api_requires_login` / `test_api_bad_dates` | 401 / 400 |
| `test_api_paginates` | 101 item: หน้าแรก 100, หน้าสอง 1 และไม่ซ้ำ |

- [ ] **Step 2: รัน test** คาดว่า FAIL: ไม่มี `sale_order_summary`
- [ ] **Step 3: เขียน `sale_order_summary`** หา id ของ item ก่อน แล้ว `prefetch_related` ใบส่งของทั้งหมด จำนวน query ต้องไม่เพิ่มตามจำนวน item
- [ ] **Step 4: เขียน view `saleOrderSummaryByComp` และ URL**
- [ ] **Step 5: รัน test** คาดว่า PASS
- [ ] **Step 6: Commit** `feat: API ยอดตามใบสั่งขายสำหรับตาชั่ง`

---

### Task 5: หน้าเว็บและ Excel

**Files:**
- Modify: `weightapp/views_sale_order.py`, `weightapp/urls.py`, `weightapp/templates/base.html:240` (ใต้เมนู Weight Table ในเงื่อนไข `WeightTable`)
- Create: `weightapp/templates/weight/saleOrderSummary.html`
- Test: `weightapp/tests_sale_order.py`

**Interfaces:**
- Consumes: `sale_order_summary`, `views.findCompanyIn(request)`
- Produces: `/saleorder/summary/` name `saleOrderSummary`, `/saleorder/summary/excel/` name `exportExcelSaleOrderSummary`

ข้อกำหนดหน้าเว็บ:
- `@login_required(login_url='login')`; ไม่มี `company_code` ใน session ให้ redirect `logout` เหมือน `weightMirrorTable`
- ตัวกรอง GET: `date_from`, `date_to` (ค่าเริ่มต้นวันที่ 1 ของเดือนนี้ถึงวันนี้), `customer`, `sale_no`
- เมนูและหัวข้อ "ยอดตามใบสั่งขาย"; หน้าละ 25 ใบสั่งขาย ห้ามตัดใบเดียวกันไปคนละหน้า
- หัวคอลัมน์: `ชนิดหิน / ใบส่งของ`, `สั่ง`, `ชั่งแล้ว`, `คงเหลือ`, `รอยอดชั่ง`, `หน่วย`; ตัวเลข 2 ตำแหน่ง; คงเหลือติดลบเป็นสีแดง; ใบส่งของพับไว้ก่อน กดเพื่อกาง
- ไม่มีข้อมูลแสดง "ไม่พบใบสั่งขายในช่วงวันที่นี้"
- Excel: ตัวกรองเดียวกัน ทุกหน้า 1 แถวต่อใบส่งของ คอลัมน์ `ใบสั่งขาย, ลูกค้า, รหัสหิน, ชนิดหิน, หน่วย, สั่ง, ชั่งแล้ว (รวม), คงเหลือ, รอยอดชั่ง, ใบส่งของ, วันที่ส่ง, เหมือง, จำนวนใบส่งของ, ชั่งแล้ว (ใบ), สถานะ` ค่าระดับ item ใส่เฉพาะแถวแรกของ item เพื่อไม่ให้รวมซ้ำ ข้อความที่ขึ้นต้นด้วย `=` ต้องเก็บเป็นข้อความ

- [ ] **Step 1: เขียน test ที่ยังไม่ผ่าน** ตั้ง login/session ตาม `tests_weight_mirror_page.py`

| test | ยืนยัน |
|---|---|
| `test_page_requires_login` | redirect ไป login |
| `test_page_shows_selected_company_only` | เห็น SO ของบริษัทที่เลือก ไม่เห็นของบริษัทอื่น |
| `test_page_and_api_same_totals` | `weighed/remaining/waiting` จาก context เท่ากับ `results` ของ API |
| `test_page_keeps_order_on_one_page` | 26 ใบสั่งขาย ใบละ 2 item: หน้าแรก 25 ใบ 50 item |
| `test_page_bad_date_uses_default` | `date_from=abc` ตอบ 200 |
| `test_excel_item_total_once` | item มี 3 ใบ: ผลรวมคอลัมน์ `สั่ง` เท่ากับ `sale_qty` ครั้งเดียว |

- [ ] **Step 2: รัน test** คาดว่า FAIL: `NoReverseMatch`
- [ ] **Step 3: เขียน view, URL, template, เมนู และ Excel** ตามข้อกำหนดข้างบน ใช้โครง class จาก `weightMirrorTable.html`
- [ ] **Step 4: รัน test ทั้งชุด** คาดว่า PASS
- [ ] **Step 5: เปิดหน้าจริงบน localhost** ตรวจจอกว้าง จอมือถือ และ dark mode
- [ ] **Step 6: Commit** `feat: หน้าและ Excel ยอดตามใบสั่งขาย`

---

### Task 6: ตรวจก่อนส่งมอบ

- [ ] **Step 1:** `venv/Scripts/python.exe manage.py makemigrations --check --dry-run` คาดว่าไม่มี migration ใหม่
- [ ] **Step 2:** `venv/Scripts/python.exe manage.py test weightapp` เทียบกับผลบน `main` ต้องไม่มี test ที่พังเพิ่ม
- [ ] **Step 3 (ผู้ใช้อนุญาตก่อน):** `migrate`, เรียก `/get_api_delivery_order_3_30am/` หนึ่งครั้ง แล้วเทียบใบสั่งขายจริง 3 ใบกับหน้า k2m โดยอย่างน้อย 1 ใบมีหินชนิดเดียวกันซ้ำ ใบที่มีใบส่งของเก่ากว่าวันที่ผูกถึงแล้วจะยังไม่ตรง ให้เลือกใบใหม่
- [ ] **Step 4:** ถ้ายอดไม่ตรง หยุดและหาสาเหตุ ห้ามเริ่มแผนส่วนที่ 2
