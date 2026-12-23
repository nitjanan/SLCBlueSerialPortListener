using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Data.Odbc;

namespace SerialPortListener
{
    public partial class TableDeliveryOrder : Form
    {
        MainForm mainForm;
        Datalayer dl;

        public class DataDO
        {
            public String do_id;
            public String docNo;
            public String deliveryDate;
            public String carCompany;
            public String carCustomer;
            public String customerId;
            public String customerName;
            public String siteId;
            public String siteName;
            public String stoneTypeId;
            public String stoneTypeName;
            public String qty;
            public String unitName;
            public String creditType; // "cash" = เงินสด, "credit-day" = เงินเชื่อ
        }

        // แจ้งเตือนใบส่งของที่เลือกไม่ได้ (ไม่พบรหัสลูกค้า / รหัสหินในฐานข้อมูลเครื่องนี้) หน้าตาเดียวกับหน้า editWeightSell ใน web app
        // สร้างใน code ไม่แก้ Designer เพื่อให้ Blue / Pink ใช้ไฟล์เดียวกันได้
        private static readonly Color MissText = Color.FromArgb(192, 57, 43);
        private static readonly Color MissRowBack = Color.FromArgb(253, 236, 234);
        private DoWarnPanel pnlDoWarn;
        private OfflineBanner pnlOffline;
        private int gridTop, dgvDOLeft;

        // ไม่ว่าง = ต่อ API ใบส่งของ (base_api id = 2) ไม่ได้ ตารางนี้แสดงจาก delivery_order ในเครื่อง (ตั้งก่อน ShowDialog)
        public string OfflineReason { get; set; }
        // false = อัปเดตยอดเที่ยว/ยอดหินจาก web app ไม่สำเร็จ
        public bool SummaryUpdated { get; set; } = true;

        public TableDeliveryOrder(MainForm parent)
        {
            InitializeComponent();
            dl = new Datalayer();
            mainForm = parent;
            setupOrderPicker();
            buildDoWarnPanel();
            Resize += (s, e) => layoutDoPanels();
        }

        // ซ้าย = ลูกค้า ; ขวา = ใบส่งของของลูกค้าที่เลือก ; ใต้ใบส่งของ = ยอดของใบที่เลือกและของใบสั่งขาย
        // ยอดของใบสั่งขายมาจาก web app หลังเปิดหน้า (loadSaleOrderTotals)
        private static readonly Color Ink = Color.FromArgb(38, 43, 51);
        private static readonly Color Muted = Color.FromArgb(110, 118, 130);
        private static readonly Color Line = Color.FromArgb(226, 230, 236);
        private static readonly Color SelectBack = Color.FromArgb(204, 226, 250);
        private static readonly Color DetailBack = Color.FromArgb(244, 246, 249);
        private const int CustomerWidth = 330, CustomerHeight = 46, OrderRowHeight = 34, DetailHeight = 122, HeaderHeight = 34;
        private ListBox lstCustomer;
        private TextBox tbCustomer;
        private List<OrderCustomer> customers = new List<OrderCustomer>();
        private DetailPanel pnlDetail;
        private Font fontGrid, fontBold, fontSmall;
        private DataTable ordersShown;
        private string totalsNote = ""; // ยอดใบสั่งขายยังไม่มา / ดึงไม่ได้
        private bool totalsFailed;

        private class DetailPanel : Panel
        {
            public DetailPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }

        private void setupOrderPicker()
        {
            // ตั้งใน code ไม่แก้ Designer ; ใช้ไฟล์เดียวกันได้ทั้ง Blue / Pink
            string family = DoWarnPanel.fontExists("Leelawadee UI") ? "Leelawadee UI" : "Tahoma";
            fontGrid = new Font(family, 12F);
            fontBold = new Font(family, 12F, FontStyle.Bold);
            fontSmall = new Font(family, 10F);

            dataGridView1.Visible = false; // ตารางเก่าใน Designer ไม่ได้ใช้

            dgvDO.AllowUserToAddRows = false;
            dgvDO.AllowUserToResizeRows = false;
            dgvDO.RowHeadersVisible = false;
            dgvDO.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            dgvDO.MultiSelect = false;
            dgvDO.BorderStyle = BorderStyle.FixedSingle;
            dgvDO.BackgroundColor = Color.White;
            dgvDO.GridColor = Line;
            dgvDO.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            dgvDO.RowTemplate.Height = OrderRowHeight;
            dgvDO.DefaultCellStyle.Font = fontGrid;
            dgvDO.DefaultCellStyle.ForeColor = Ink;
            dgvDO.DefaultCellStyle.SelectionBackColor = SelectBack;
            dgvDO.DefaultCellStyle.SelectionForeColor = Ink;
            dgvDO.EnableHeadersVisualStyles = false;
            dgvDO.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            dgvDO.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            dgvDO.ColumnHeadersHeight = HeaderHeight;
            dgvDO.ColumnHeadersDefaultCellStyle.Font = fontSmall;
            dgvDO.ColumnHeadersDefaultCellStyle.BackColor = Color.White;
            dgvDO.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            dgvDO.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.White;
            dgvDO.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;

            // คอลัมน์อื่นซ่อนไว้ ไม่ลบ เพราะ setDatoDo อ่านค่าไปหน้าชั่ง
            foreach (DataGridViewColumn column in dgvDO.Columns)
                column.Visible = false;
            dgvDO.Columns.Add(new DataGridViewTextBoxColumn { Name = "trips", DataPropertyName = "trips" });
            int at = 0;
            setColumn("doc_no", "ใบส่งของ", 150, at++);
            setColumn("product_name", "หิน", 120, at++);
            setColumn("site_name", "หน้างาน", 200, at++);
            setColumn("qty_rem", "คงเหลือ", 120, at++);
            setColumn("trips", "เหลือ (เที่ยว)", 185, at++);
            dgvDO.Columns["site_name"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            foreach (string name in new[] { "qty_rem", "trips" })
            {
                dgvDO.Columns[name].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                dgvDO.Columns[name].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }

            lstCustomer = new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = CustomerHeight,
                IntegralHeight = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                Font = fontGrid,
            };
            lstCustomer.DrawItem += lstCustomer_DrawItem;
            lstCustomer.SelectedIndexChanged += (s, e) => showCustomerOrders(null);
            Controls.Add(lstCustomer);

            tbCustomer = new TextBox { Font = fontGrid };
            tbCustomer.HandleCreated += (s, e) => SendMessage(tbCustomer.Handle, 0x1501, (IntPtr)1, "ค้นหาลูกค้า (ชื่อ / รหัส)"); // EM_SETCUEBANNER
            tbCustomer.TextChanged += (s, e) => showCustomers();
            tbCustomer.KeyDown += tbCustomer_KeyDown;
            Controls.Add(tbCustomer);
            Shown += (s, e) => tbCustomer.Focus(); // เปิดหน้าแล้วพิมพ์ค้นได้เลย

            pnlDetail = new DetailPanel { BackColor = DetailBack };
            pnlDetail.Paint += pnlDetail_Paint;
            Controls.Add(pnlDetail);
            dgvDO.SelectionChanged += (s, e) => pnlDetail.Invalidate();

            // เตี้ยกว่าหน้าชั่งเล็กน้อย ; กว้างขึ้นเท่าที่จอมี
            label3.Anchor = cbbSearchDO.Anchor = btSearchDO.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btSelect.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            Size screen = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            Size = new Size(Width + Math.Max(0, Math.Min(60, screen.Width - Width)),
                Math.Max(Height, Math.Min(mainForm.Height - 40, screen.Height)));
        }

        private void setColumn(string name, string header, int width, int position)
        {
            DataGridViewColumn column = dgvDO.Columns[name];
            column.HeaderText = header;
            column.Width = width;
            column.DisplayIndex = position;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.Visible = true;
        }

        private DataRowView currentOrder()
        {
            return dgvDO.CurrentRow == null ? null : dgvDO.CurrentRow.DataBoundItem as DataRowView;
        }

        // กดค้นหาใหม่ : คงลูกค้าและใบที่เลือกไว้ถ้ายังมีอยู่
        private void showOrders(DataTable orders)
        {
            ordersShown = orders;
            customers = SaleOrderReportData.CustomersOf(orders);
            showCustomers();
        }

        private void showCustomers()
        {
            DataRowView order = currentOrder();
            string doc = order == null ? null : order["doc_no"].ToString();
            OrderCustomer old = lstCustomer.SelectedItem as OrderCustomer;

            List<OrderCustomer> found = SaleOrderReportData.MatchCustomers(customers, tbCustomer.Text);
            lstCustomer.BeginUpdate();
            lstCustomer.Items.Clear();
            lstCustomer.Items.AddRange(found.ToArray());
            if (found.Count > 0)
                lstCustomer.SelectedIndex = Math.Max(0, old == null ? -1 : found.FindIndex(c => c.Key == old.Key));
            lstCustomer.EndUpdate();
            showCustomerOrders(doc);
        }

        // ลูกศรขึ้น/ลง = เลื่อนลูกค้า ; Enter = ไปที่ใบส่งของ ; Esc = ล้างคำค้น
        private void tbCustomer_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                int index = lstCustomer.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
                if (index >= 0 && index < lstCustomer.Items.Count)
                    lstCustomer.SelectedIndex = index;
            }
            else if (e.KeyCode == Keys.Enter)
                dgvDO.Focus();
            else if (e.KeyCode == Keys.Escape)
                tbCustomer.Clear();
            else
                return;
            e.Handled = e.SuppressKeyPress = true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string lParam);

        private void showCustomerOrders(string selectDoc)
        {
            if (ordersShown == null)
                return;
            dgvDO.DataSource = SaleOrderReportData.OrdersOf(ordersShown, lstCustomer.SelectedItem as OrderCustomer);
            foreach (DataGridViewRow row in dgvDO.Rows)
                if (row.Cells["doc_no"].Value.ToString() == selectDoc)
                    dgvDO.CurrentCell = row.Cells["doc_no"];
            pnlDetail.Invalidate();
        }

        private void lstCustomer_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;
            var customer = (OrderCustomer)lstCustomer.Items[e.Index];
            using (var back = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? SelectBack : Color.White))
                e.Graphics.FillRectangle(back, e.Bounds);
            using (var pen = new Pen(Line))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            int left = e.Bounds.Left + 10, width = e.Bounds.Width - 20;
            text(e.Graphics, customer.Name == "" ? "(ไม่มีชื่อลูกค้า)" : customer.Name, fontGrid, customer.Missing ? MissText : Ink,
                new Rectangle(left, e.Bounds.Top + 3, width, 24), false);
            text(e.Graphics, customer.Code, fontSmall, Muted, new Rectangle(left, e.Bounds.Top + 26, width - 60, 19), false);
            text(e.Graphics, customer.Count + " ใบ", fontSmall, Muted, new Rectangle(left + width - 60, e.Bounds.Top + 26, 60, 19), true);
        }

        //                                                  สั่ง      ชั่งแล้ว      คงเหลือ
        //  ใบสั่งขาย   SO2611-000096  หินฝุ่น            1,500.00     42.28     1,457.72  ตัน
        //  ใบส่งของ   DO2612-000945                       30.00         -        30.00  ตัน
        //  หมายเหตุ   ...
        private void pnlDetail_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var pen = new Pen(Color.FromArgb(200, 205, 212)))
                g.DrawRectangle(pen, 0, 0, pnlDetail.Width - 1, pnlDetail.Height - 1);

            DataRowView row = currentOrder();
            if (row == null)
            {
                text(g, customers.Count > 0 ? "ไม่พบลูกค้าที่ค้นหา" : "ไม่มีใบส่งของ", fontGrid, Muted, new Rectangle(14, 0, pnlDetail.Width - 28, pnlDetail.Height), false);
                return;
            }

            int unit = pnlDetail.Width - 52, column = 110, numbers = unit - 3 * column;
            string[] heads = { "สั่ง", "ชั่งแล้ว", "คงเหลือ" };
            for (int i = 0; i < 3; i++)
                text(g, heads[i], fontSmall, Muted, new Rectangle(numbers + i * column, 6, column - 6, 22), true);

            string saleNo = row["sale_no"].ToString();
            detailName(g, 28, "ใบสั่งขาย", saleNo == "" ? "ไม่มีเลขใบสั่งขาย" : saleNo, saleNo == "" ? "" : row["product_name"].ToString(), numbers);
            if (row["so_weighed"] != DBNull.Value)
                detailNumbers(g, 28, numbers, column, row, "sale_qty", "so_weighed", "so_remaining");
            else
                text(g, totalsNote != "" ? totalsNote : saleNo == "" ? "" : "web app ยังไม่มียอดของใบสั่งขายนี้", fontSmall,
                    totalsFailed ? MissText : Muted, new Rectangle(numbers - 60, 28, 3 * column + 100, 28), true);

            detailName(g, 58, "ใบส่งของ", row["doc_no"].ToString(), "", numbers);
            detailNumbers(g, 58, numbers, column, row, "qty", "qty_tot", "qty_rem");

            string note = row["note"].ToString().Trim();
            text(g, "หมายเหตุ", fontSmall, Muted, new Rectangle(14, 88, 80, 28), false);
            text(g, note == "" ? "-" : note, fontSmall, Ink, new Rectangle(94, 88, pnlDetail.Width - 108, 28), false);
        }

        private void detailName(Graphics g, int top, string label, string no, string stone, int right)
        {
            text(g, label, fontSmall, Muted, new Rectangle(14, top, 80, 28), false);
            text(g, no, fontBold, Ink, new Rectangle(94, top, 150, 28), false);
            text(g, stone, fontGrid, Ink, new Rectangle(244, top, right - 244, 28), false);
        }

        private void detailNumbers(Graphics g, int top, int left, int column, DataRowView row, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                decimal number;
                bool known = decimal.TryParse(row[names[i]].ToString(), out number);
                text(g, known ? number.ToString("#,##0.00") : "-", i == 2 ? fontBold : fontGrid,
                    number < 0 ? Color.Red : Ink, new Rectangle(left + i * column, top, column - 6, 28), true);
            }
            text(g, row["unit_name"].ToString(), fontSmall, Muted, new Rectangle(left + 3 * column, top, 46, 28), false);
        }

        private static void text(Graphics g, string value, Font font, Color color, Rectangle area, bool toRight)
        {
            TextRenderer.DrawText(g, value, font, area, color, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
                (toRight ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        // ใบของวันนี้เว็บมักยังไม่มี : ดูย้อนหลังเพื่อได้ยอดจากใบก่อนหน้าของใบสั่งขายเดียวกัน
        private const int SaleOrderDays = 60;

        // ดึงนอก UI thread : เลือกใบส่งของได้ทันทีไม่ต้องรอ ; ดึงไม่ได้ก็ยังเลือกได้
        private async void loadSaleOrderTotals(DataTable dt, DateTime date)
        {
            showTotalsNote("กำลังดึงยอด...", false);
            try
            {
                List<SaleOrderReportItem> items = await Task.Run(() =>
                    SaleOrderReportApi.FetchAsync(new Datalayer(), date.AddDays(-SaleOrderDays), date, "", ""));
                if (IsDisposed || ordersShown != dt)
                    return; // กดค้นหาใหม่แล้ว
                SaleOrderReportData.FillTotals(dt, items);
                showTotalsNote("", false);
            }
            catch (Exception ex)
            {
                if (IsDisposed || ordersShown != dt)
                    return;
                showTotalsNote("ดึงยอดไม่ได้ : " + ex.GetBaseException().Message, true);
            }
        }

        private void showTotalsNote(string note, bool failed)
        {
            totalsNote = note;
            totalsFailed = failed;
            pnlDetail.Invalidate();
        }

        private void buildDoWarnPanel()
        {
            gridTop = dgvDO.Top;
            dgvDOLeft = dgvDO.Left;

            pnlDoWarn = new DoWarnPanel
            {
                Location = new Point(dgvDO.Left, gridTop),
                Width = dgvDO.Width,
                BackColor = BackColor,
                Visible = false
            };
            Controls.Add(pnlDoWarn);
            pnlDoWarn.BringToFront();

            pnlOffline = new OfflineBanner
            {
                Location = new Point(dgvDO.Left, gridTop),
                Width = dgvDO.Width,
                Height = OfflineBanner.PreferredHeight,
                BackColor = BackColor,
                Visible = false
            };
            Controls.Add(pnlOffline);
            pnlOffline.BringToFront();
        }

        // จัดตำแหน่ง: แถบออฟไลน์ -> กล่องรหัสที่ไม่พบ -> ตาราง (ลูกค้าซ้าย ใบส่งของขวา ; เต็มพื้นที่เหนือปุ่มเลือก)
        private void layoutDoPanels()
        {
            int y = gridTop;
            int bottom = btSelect.Top - 10;
            int left = dgvDOLeft, width = ClientSize.Width - 2 * left;
            if (bottom - y < 200)
                return; // ย่อหน้าต่างเก็บ
            pnlOffline.Width = pnlDoWarn.Width = width;

            pnlOffline.Visible = !string.IsNullOrEmpty(OfflineReason);
            if (pnlOffline.Visible)
            {
                pnlOffline.Reason = OfflineReason;
                pnlOffline.SummaryUpdated = SummaryUpdated;
                pnlOffline.Top = y;
                pnlOffline.Invalidate();
                y += pnlOffline.Height + 6;
            }

            if (pnlDoWarn.Groups.Count > 0)
            {
                // ตารางต้องเหลือที่อย่างน้อยครึ่งหนึ่งของพื้นที่ที่เหลือ
                int height = Math.Min(pnlDoWarn.MeasureHeight(), (bottom - y) / 2);
                pnlDoWarn.Top = y;
                pnlDoWarn.Height = height;
                pnlDoWarn.Visible = true;
                pnlDoWarn.Invalidate();
                y += height + 6;
            }
            else
            {
                pnlDoWarn.Visible = false;
            }

            int right = left + CustomerWidth + 10;
            tbCustomer.SetBounds(left, y, CustomerWidth, tbCustomer.Height);
            int listTop = tbCustomer.Bottom + 6;
            lstCustomer.SetBounds(left, listTop, CustomerWidth, bottom - listTop);
            dgvDO.SetBounds(right, y, left + width - right, bottom - y - DetailHeight - 8);
            pnlDetail.SetBounds(right, bottom - DetailHeight, dgvDO.Width, DetailHeight);
        }

        private static bool rowFlag(DataRowView row, string column)
        {
            if (row == null || !row.Row.Table.Columns.Contains(column) || row[column] == DBNull.Value)
                return true; // ไม่มีข้อมูล flag = ไม่บล็อก (เหมือนเดิม)
            return Convert.ToInt32(row[column]) == 1;
        }

        // ข้อความว่าใบส่งของนี้เลือกไม่ได้เพราะอะไร (ว่าง = เลือกได้)
        private static string doMissingText(DataRowView row)
        {
            List<string> msgs = new List<string>();
            if (!rowFlag(row, "has_customer"))
                msgs.Add("ไม่พบรหัสลูกค้า " + (row["customer_code"] ?? "").ToString().Trim() + " ในระบบ");
            if (!rowFlag(row, "has_stone"))
                msgs.Add("ไม่พบรหัสหิน " + (row["product_code"] ?? "").ToString().Trim() + " ในระบบ");
            return string.Join(", ", msgs);
        }

        // สรุปรหัสลูกค้า / รหัสหิน ที่ไม่มีในเครื่องเหนือตาราง ให้ user รู้ว่าตัวแดงคืออะไรและต้องทำอะไร
        private void showDoMissingWarn(DataTable dt)
        {
            var groups = new List<DoMissGroup>();
            var byKey = new Dictionary<string, DoMissGroup>();
            var badDocs = new HashSet<string>();

            foreach (DataRowView row in dt.DefaultView)
            {
                string doc = (row["doc_no"] ?? "").ToString();
                if (!rowFlag(row, "has_customer"))
                    addMissing("ลูกค้า", row["customer_code"], row["customer_name"], doc, groups, byKey, badDocs);
                if (!rowFlag(row, "has_stone"))
                    addMissing("ชนิดหิน", row["product_code"], row["product_name"], doc, groups, byKey, badDocs);
            }

            pnlDoWarn.Groups = groups;
            pnlDoWarn.DocCount = badDocs.Count;
            layoutDoPanels();
        }

        private static void addMissing(string kind, object code, object name, string doc,
            List<DoMissGroup> groups, Dictionary<string, DoMissGroup> byKey, HashSet<string> badDocs)
        {
            string c = (code ?? "").ToString().Trim();
            if (c == "") c = "(ว่าง)";
            string key = kind + "|" + c;
            DoMissGroup g;
            if (!byKey.TryGetValue(key, out g))
            {
                g = new DoMissGroup { Kind = kind, Code = c, Name = (name ?? "").ToString().Trim() };
                byKey[key] = g;
                groups.Add(g);
            }
            g.Docs.Add(doc);
            badDocs.Add(doc);
        }

        private class DoMissGroup
        {
            public string Kind, Code, Name;
            public List<string> Docs = new List<string>();
        }

        // กล่องแจ้งเตือนวาดเอง: การ์ดสีครีม แถบส้มซ้าย ไอคอน "!" หัวข้อ + คำอธิบาย
        // แต่ละรหัสเป็นกรอบ มีป้ายประเภท รหัส/ชื่อสีแดง และเลขที่ใบส่งของเป็นป้ายเล็ก
        private class DoWarnPanel : Panel
        {
            private static readonly Color Back = Color.FromArgb(255, 248, 232);
            private static readonly Color Border = Color.FromArgb(240, 220, 174);
            private static readonly Color Accent = Color.FromArgb(242, 181, 68);
            private static readonly Color Text = Color.FromArgb(91, 69, 16);
            private static readonly Color Muted = Color.FromArgb(138, 109, 43);
            private static readonly Color Code = Color.FromArgb(192, 57, 43);
            private static readonly Color ItemBack = Color.FromArgb(255, 252, 244);

            public List<DoMissGroup> Groups = new List<DoMissGroup>();
            public int DocCount;

            private readonly Font fTitle, fSub, fBadge, fCode, fName, fChip, fHint, fIcon;
            private const TextFormatFlags Tf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

            public DoWarnPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                string ui = fontExists("Leelawadee UI") ? "Leelawadee UI" : "Tahoma";
                string mono = fontExists("Consolas") ? "Consolas" : "Courier New";
                fTitle = new Font(ui, 11F, FontStyle.Bold);
                fSub = new Font(ui, 9F);
                fBadge = new Font(ui, 8.25F, FontStyle.Bold);
                fCode = new Font(mono, 10F, FontStyle.Bold);
                fName = new Font(ui, 10F);
                fChip = new Font(mono, 8.25F);
                fHint = new Font(ui, 9F);
                fIcon = new Font(ui, 10F, FontStyle.Bold);
            }

            internal static bool fontExists(string name)
            {
                using (Font f = new Font(name, 9F))
                    return string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase);
            }

            public int MeasureHeight()
            {
                using (Graphics g = CreateGraphics())
                    return render(g, false);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                render(e.Graphics, true);
            }

            internal static GraphicsPath rounded(Rectangle r, int radius)
            {
                int d = radius * 2;
                GraphicsPath p = new GraphicsPath();
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                return p;
            }

            private static Size measure(Graphics g, string s, Font f)
            {
                return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Tf);
            }

            private int render(Graphics g, bool draw)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = ClientSize.Width;

                if (draw)
                {
                    Rectangle card = new Rectangle(0, 0, w - 1, ClientSize.Height - 1);
                    using (GraphicsPath p = rounded(card, 6))
                    using (SolidBrush b = new SolidBrush(Back))
                    using (Pen pen = new Pen(Border))
                    {
                        g.FillPath(b, p);
                        g.DrawPath(pen, p);
                    }
                    using (GraphicsPath p = rounded(new Rectangle(0, 0, 5, ClientSize.Height - 1), 2))
                    using (SolidBrush b = new SolidBrush(Accent))
                        g.FillPath(b, p);
                }

                int x = 18, y = 8;

                // ไอคอน "!"
                if (draw)
                {
                    Rectangle icon = new Rectangle(x, y, 22, 22);
                    using (SolidBrush b = new SolidBrush(Accent))
                        g.FillEllipse(b, icon);
                    TextRenderer.DrawText(g, "!", fIcon, icon, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                int tx = x + 32;
                string title = "มี " + DocCount + " ใบส่งของที่ยังเลือกไม่ได้";
                Size ts = measure(g, title, fTitle);
                // คำอธิบายสีจางต่อท้ายหัวข้อในบรรทัดเดียวกัน (ประหยัดความสูง ให้ตารางเหลือที่มากขึ้น)
                string sub = "รหัสในใบส่งของไม่มีในระบบ (แสดงเป็นตัวหนังสือสีแดงในตาราง)";
                Size ss = measure(g, sub, fSub);
                int titleH = Math.Max(22, ts.Height);
                if (draw)
                {
                    TextRenderer.DrawText(g, title, fTitle, new Point(tx, y + (titleH - ts.Height) / 2), Text, Tf);
                    TextRenderer.DrawText(g, sub, fSub, new Point(tx + ts.Width + 12, y + (titleH - ss.Height) / 2 + 1), Muted, Tf);
                }
                y += titleH + 6;

                int itemW = w - tx - 14;
                foreach (DoMissGroup grp in Groups)
                {
                    int h = renderItem(g, grp, tx, y, itemW, false);
                    if (draw)
                    {
                        using (GraphicsPath p = rounded(new Rectangle(tx, y, itemW, h), 5))
                        using (SolidBrush b = new SolidBrush(ItemBack))
                        using (Pen pen = new Pen(Border))
                        {
                            g.FillPath(b, p);
                            g.DrawPath(pen, p);
                        }
                        renderItem(g, grp, tx, y, itemW, true);
                    }
                    y += h + 4;
                }

                string hint = "เพิ่มข้อมูลลูกค้า / ชนิดหิน ให้ตรงกับรหัสก่อน แล้วกด \"ค้นหา\" ใหม่";
                Size hs = measure(g, hint, fHint);
                y += 2;
                if (draw) TextRenderer.DrawText(g, hint, fHint, new Point(tx, y), Muted, Tf);
                y += hs.Height + 8;
                return y;
            }

            // บรรทัดเดียว: [ป้ายประเภท] รหัส ชื่อ   [เลขที่ใบส่งของ] [..]  (ป้ายเลขที่ขึ้นบรรทัดใหม่เมื่อไม่พอ)
            private int renderItem(Graphics g, DoMissGroup grp, int x, int y, int w, bool draw)
            {
                int cx = x + 10, top = y + 5;

                Size bs = measure(g, grp.Kind, fBadge);
                Rectangle badge = new Rectangle(cx, top, bs.Width + 16, bs.Height + 4);
                Size cs = measure(g, grp.Code, fCode);
                Size ns = measure(g, grp.Name, fName);
                int lineH = Math.Max(badge.Height, Math.Max(cs.Height, ns.Height));

                if (draw)
                {
                    using (GraphicsPath p = rounded(badge, badge.Height / 2))
                    using (SolidBrush b = new SolidBrush(Accent))
                        g.FillPath(b, p);
                    TextRenderer.DrawText(g, grp.Kind, fBadge, badge, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    int codeX = badge.Right + 8;
                    TextRenderer.DrawText(g, grp.Code, fCode, new Point(codeX, top + (lineH - cs.Height) / 2), Code, Tf);
                    TextRenderer.DrawText(g, grp.Name, fName, new Point(codeX + cs.Width + 8, top + (lineH - ns.Height) / 2), Code, Tf);
                }

                // ป้ายเลขที่ใบส่งของเริ่มต่อท้ายชื่อ ถ้าไม่พอขึ้นบรรทัดใหม่ใต้ป้ายประเภท
                int nameRight = badge.Right + 8 + cs.Width + 8 + ns.Width;
                int chipX = nameRight + 16, chipH = 0;
                int chipY = top;
                foreach (string doc in grp.Docs)
                {
                    Size ds = measure(g, doc, fChip);
                    Rectangle chip = new Rectangle(chipX, chipY, ds.Width + 12, ds.Height + 6);
                    if (chipY == top)
                        chip.Y = top + (lineH - chip.Height) / 2; // จัดกึ่งกลางแนวตั้งกับบรรทัดแรก
                    if (chip.Right > x + w - 10)
                    {
                        chipX = cx;
                        chipY = (chipY == top ? top + lineH : chipY + chip.Height) + 4;
                        chip.Location = new Point(chipX, chipY);
                    }
                    if (draw)
                    {
                        using (GraphicsPath p = rounded(chip, 3))
                        using (Pen pen = new Pen(Border))
                        {
                            g.FillPath(Brushes.White, p);
                            g.DrawPath(pen, p);
                        }
                        TextRenderer.DrawText(g, doc, fChip, chip, Text,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    chipX = chip.Right + 5;
                    chipH = chip.Height;
                }
                int bottom = chipY == top ? top + lineH : chipY + chipH;
                return (bottom + 5) - y;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    fTitle.Dispose(); fSub.Dispose(); fBadge.Dispose(); fCode.Dispose();
                    fName.Dispose(); fChip.Dispose(); fHint.Dispose(); fIcon.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        // แถบแจ้งว่ากำลังใช้ใบส่งของในเครื่อง (ต่อ API ใบส่งของไม่ได้) สไตล์เดียวกับ DoWarnPanel แต่โทนแดง
        //  (!)  ใช้ข้อมูลใบส่งของในเครื่อง  [ออฟไลน์]
        //       ข้อมูลอาจไม่เป็นปัจจุบัน · ใบส่งของใหม่ที่ยังไม่เคยดึงลงเครื่องจะไม่แสดง
        //       [สาเหตุ] ข้อความที่อ่านง่าย   รายละเอียดทางเทคนิค (สีจาง)        [ยอดเที่ยว / ยอดหิน ยังไม่อัปเดต]
        private class OfflineBanner : Panel
        {
            private static readonly Color Back = Color.FromArgb(253, 240, 238);
            private static readonly Color Border = Color.FromArgb(241, 196, 190);
            private static readonly Color Accent = Color.FromArgb(214, 69, 65);
            private static readonly Color Text = Color.FromArgb(122, 31, 27);
            private static readonly Color Muted = Color.FromArgb(150, 98, 94);
            private static readonly Color Faint = Color.FromArgb(176, 140, 137);
            private static readonly Color AmberBack = Color.FromArgb(255, 243, 214);
            private static readonly Color AmberBorder = Color.FromArgb(240, 210, 140);
            private static readonly Color AmberText = Color.FromArgb(122, 86, 10);

            public string Reason = "";
            public bool SummaryUpdated = true;

            private readonly Font fTitle, fSub, fPill, fReason, fTech, fIcon;
            private const TextFormatFlags Tf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            private const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

            public const int PreferredHeight = 80;

            public OfflineBanner()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                string ui = DoWarnPanel.fontExists("Leelawadee UI") ? "Leelawadee UI" : "Tahoma";
                string mono = DoWarnPanel.fontExists("Consolas") ? "Consolas" : "Courier New";
                fTitle = new Font(ui, 11F, FontStyle.Bold);
                fSub = new Font(ui, 9F);
                fPill = new Font(ui, 8.25F, FontStyle.Bold);
                fReason = new Font(ui, 9.75F, FontStyle.Bold);
                fTech = new Font(mono, 8.25F);
                fIcon = new Font(ui, 10F, FontStyle.Bold);
            }

            // แปลง error จากระบบเป็นข้อความที่ user เข้าใจ ส่วนข้อความเดิมแสดงเป็นรายละเอียดสีจาง
            private static string friendly(string reason, out string tech)
            {
                tech = "";
                string r = reason ?? "";
                int colon = r.IndexOf(" : ", StringComparison.Ordinal);
                string detail = colon >= 0 ? r.Substring(colon + 3) : r;
                string lower = r.ToLowerInvariant();

                if (lower.Contains("could not be resolved") || lower.Contains("no such host"))
                {
                    int q1 = detail.IndexOf('\''), q2 = q1 >= 0 ? detail.IndexOf('\'', q1 + 1) : -1;
                    tech = q2 > q1 ? detail.Substring(q1 + 1, q2 - q1 - 1) : detail;
                    return "ไม่มี internet หรือหาชื่อ server ไม่เจอ";
                }
                if (lower.Contains("unable to connect") || lower.Contains("actively refused") || lower.Contains("connection"))
                {
                    tech = detail;
                    return "เชื่อมต่อ server ไม่ได้";
                }
                if (r.StartsWith("หมดเวลา"))
                    return "server ตอบช้าเกินไป (เกิน 30 วินาที)";
                if (r.StartsWith("API ตอบกลับ HTTP"))
                {
                    tech = r.Substring("API ตอบกลับ ".Length);
                    if (r.Contains("HTTP 401") || r.Contains("HTTP 403"))
                        return "API ไม่อนุญาต (token ใน base_api id = 2 ไม่ถูกต้อง)";
                    return "API ใบส่งของตอบกลับผิดพลาด";
                }
                tech = detail;
                return colon >= 0 ? r.Substring(0, colon) : "ดึงใบส่งของไม่สำเร็จ";
            }

            private static void pill(Graphics g, Rectangle r, string text, Font f, Color back, Color border, Color fore)
            {
                using (GraphicsPath p = DoWarnPanel.rounded(r, r.Height / 2))
                using (SolidBrush b = new SolidBrush(back))
                {
                    g.FillPath(b, p);
                    if (border != Color.Empty)
                        using (Pen pen = new Pen(border))
                            g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, text, f, r, fore, Center);
            }

            private static Size measure(Graphics g, string s, Font f)
            {
                return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Tf);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = ClientSize.Width, h = ClientSize.Height;

                // การ์ด + แถบแดงซ้าย
                using (GraphicsPath p = DoWarnPanel.rounded(new Rectangle(0, 0, w - 1, h - 1), 6))
                using (SolidBrush b = new SolidBrush(Back))
                using (Pen pen = new Pen(Border))
                {
                    g.FillPath(b, p);
                    g.DrawPath(pen, p);
                }
                using (GraphicsPath p = DoWarnPanel.rounded(new Rectangle(0, 0, 5, h - 1), 2))
                using (SolidBrush b = new SolidBrush(Accent))
                    g.FillPath(b, p);

                int x = 18, y = 9, tx = 50;

                // แถว 1: ไอคอน + หัวข้อ + ป้าย "ออฟไลน์"
                Rectangle icon = new Rectangle(x, y, 22, 22);
                using (SolidBrush b = new SolidBrush(Accent))
                    g.FillEllipse(b, icon);
                TextRenderer.DrawText(g, "!", fIcon, icon, Color.White, Center);

                string title = "ใช้ข้อมูลใบส่งของในเครื่อง";
                Size ts = measure(g, title, fTitle);
                TextRenderer.DrawText(g, title, fTitle, new Point(tx, y + (22 - ts.Height) / 2), Text, Tf);
                Size ps = measure(g, "ออฟไลน์", fPill);
                pill(g, new Rectangle(tx + ts.Width + 10, y + 2, ps.Width + 16, 18), "ออฟไลน์", fPill, Accent, Color.Empty, Color.White);
                y += 26;

                // แถว 2: คำอธิบาย
                string sub = "เชื่อมต่อ API ใบส่งของไม่ได้   ·   ข้อมูลอาจไม่เป็นปัจจุบัน   ·   ใบส่งของใหม่ที่ยังไม่เคยดึงลงเครื่องจะไม่แสดง";
                Size ss = measure(g, sub, fSub);
                TextRenderer.DrawText(g, sub, fSub, new Point(tx, y), Muted, Tf);
                y += ss.Height + 7;

                // แถว 3: [สาเหตุ] ข้อความอ่านง่าย  รายละเอียด          [ยอดยังไม่อัปเดต] (ชิดขวา)
                string tech;
                string reason = friendly(Reason, out tech);
                Size ls = measure(g, "สาเหตุ", fPill);
                Rectangle lbl = new Rectangle(tx, y, ls.Width + 16, 20);
                pill(g, lbl, "สาเหตุ", fPill, Color.White, Border, Accent);

                int rightLimit = w - 14;
                if (!SummaryUpdated)
                {
                    string warn = "ยอดเที่ยว / ยอดหิน ยังไม่อัปเดตจาก web app";
                    Size wsz = measure(g, warn, fPill);
                    Rectangle wr = new Rectangle(w - 14 - (wsz.Width + 20), y, wsz.Width + 20, 20);
                    pill(g, wr, warn, fPill, AmberBack, AmberBorder, AmberText);
                    rightLimit = wr.Left - 12;
                }

                Size rs = measure(g, reason, fReason);
                int rx = lbl.Right + 8;
                TextRenderer.DrawText(g, reason, fReason,
                    new Rectangle(rx, y + (20 - rs.Height) / 2, Math.Max(0, rightLimit - rx), rs.Height), Text, Tf | TextFormatFlags.EndEllipsis);
                int techX = rx + rs.Width + 12;
                if (tech != "" && techX < rightLimit)
                {
                    Size tsz = measure(g, tech, fTech);
                    TextRenderer.DrawText(g, tech, fTech,
                        new Rectangle(techX, y + (20 - tsz.Height) / 2, rightLimit - techX, tsz.Height), Faint, Tf | TextFormatFlags.EndEllipsis);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    fTitle.Dispose(); fSub.Dispose(); fPill.Dispose();
                    fReason.Dispose(); fTech.Dispose(); fIcon.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private void TableDeliveryOrder_Load(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(OfflineReason))
                Text += "  (ข้อมูลในเครื่อง)";


            //dgvDO.Columns[3].DefaultCellStyle.BackColor = Color.DarkSeaGreen;
            //dgvDO.Columns[5].DefaultCellStyle.BackColor = Color.DarkSeaGreen;
            //dgvDO.Columns[10].DefaultCellStyle.BackColor = Color.DarkSeaGreen;

            // ถ้าค่า = 0 ให้ตัวอักษรเป็นสีแดง
            dgvDO.CellFormatting += dgvDO_CellFormatting;

            try
            {
                // เลือก "ยังไม่สำเร็จ"
                cbbSearchDO.SelectedItem = "ยังไม่สำเร็จ";

                // โหลดข้อมูล
                setSearchDataDO();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }

            // แสดงแถบ "ใช้ข้อมูลในเครื่อง" แม้ query ใบส่งของจะไม่สำเร็จ
            layoutDoPanels();
        }

        private void dgvDO_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            // ใบส่งของที่เลือกไม่ได้: พื้นแถวแดงอ่อน + เลขที่ใบ / หินที่ไม่พบเป็นตัวแดง + tooltip บอกเหตุผล
            if (e.RowIndex >= 0)
            {
                DataGridViewRow gridRow = dgvDO.Rows[e.RowIndex];
                DataRowView row = gridRow.DataBoundItem as DataRowView;
                if (row != null)
                {
                    string missing = doMissingText(row);
                    if (missing != "")
                    {
                        e.CellStyle.BackColor = MissRowBack;
                        string col = dgvDO.Columns[e.ColumnIndex].Name;
                        if (col == "doc_no" || (col == "product_name" && !rowFlag(row, "has_stone")))
                        {
                            e.CellStyle.ForeColor = MissText;
                            e.CellStyle.SelectionForeColor = MissText;
                        }
                        gridRow.Cells[e.ColumnIndex].ToolTipText = missing + " ยังเลือกใบส่งของนี้ไม่ได้";
                    }
                }
            }

            // ติดลบ (ชั่งเกิน) = แดง
            decimal number;
            if (e.RowIndex >= 0 && dgvDO.Columns[e.ColumnIndex].Name == "qty_rem"
                && e.Value != null && decimal.TryParse(e.Value.ToString(), out number))
            {
                e.Value = number.ToString("#,##0.00");
                e.FormattingApplied = true;
                if (number < 0)
                    e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Color.Red;
            }
        }

        private void prepareDataDOToMainForm()
        {
            // บล็อกใบส่งของที่ไม่พบรหัสลูกค้า / รหัสหินในเครื่อง (เหมือน selectDeliveryOrder ใน web app)
            DataRowView selected = currentOrder();
            if (selected == null)
            {
                MessageBox.Show("กรุณาเลือกใบส่งของ (DO)", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string missing = doMissingText(selected);
            if (missing != "")
            {
                MessageBox.Show(missing + "\nไม่สามารถอ้างอิงใบส่งของ " + selected["doc_no"] + " ได้\n\nกรุณาเพิ่มข้อมูลลูกค้า / ชนิดหิน ให้ตรงกับรหัสก่อน แล้วกด \"ค้นหา\" ใหม่",
                    "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (mainForm.isHaveDataOld()){
                DialogResult result = MessageBox.Show(
                    "มีข้อมูลค้างที่รายการชั่ง ต้องการแทนที่ข้อมูลเดิมหรือไม่ ?",
                    "ยืนยันการทำรายการ",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (result == DialogResult.No) {
                    return; // กด No ออกจาก method เลย
                } else if (result == DialogResult.Yes) {
                    setDatoDo();
                }
            }
            else {

                setDatoDo();
            }

        }

        private void setDatoDo() {
            //set old do id
            mainForm.setOldDOId();

            //reset old do id
            mainForm.resetFromDO();

            DataDO data_do = new DataDO();
            if (dgvDO.CurrentRow != null) // ลูกค้าหนึ่งรายมีใบเดียวได้
            {
                data_do.do_id = dgvDO.CurrentRow.Cells["do_id2"].Value.ToString();
                data_do.docNo = dgvDO.CurrentRow.Cells["doc_no"].Value.ToString();

                data_do.deliveryDate = dgvDO.CurrentRow.Cells["delivery_date"].Value.ToString();
                data_do.carCompany = dgvDO.CurrentRow.Cells["car_company"].Value.ToString();

                data_do.carCustomer = dgvDO.CurrentRow.Cells["car_customer"].Value.ToString();
                // ส่งเฉพาะรหัสลูกค้า / รหัสหิน — ชื่อจะ get จาก database ในเครื่องที่ MainForm.setDataFromTableDo
                data_do.customerId = (dgvDO.CurrentRow.Cells["customer_code"].Value ?? "").ToString().Trim();
                data_do.siteId = dgvDO.CurrentRow.Cells["site_id"].Value.ToString();
                data_do.siteName = dgvDO.CurrentRow.Cells["site_name"].Value.ToString();
                data_do.stoneTypeId = (dgvDO.CurrentRow.Cells["product_code"].Value ?? "").ToString().Trim();

                data_do.qty = dgvDO.CurrentRow.Cells["qty2"].Value.ToString();

                data_do.unitName = dgvDO.CurrentRow.Cells["unit_name"].Value.ToString();

                // credit_type ไม่ได้แสดงใน grid: อ่านจากแถวข้อมูลที่ bind อยู่
                DataRowView rowView = dgvDO.CurrentRow.DataBoundItem as DataRowView;
                if (rowView != null && rowView.Row.Table.Columns.Contains("credit_type"))
                    data_do.creditType = (rowView["credit_type"] ?? "").ToString().Trim();

                mainForm.setDataFromTableDo(data_do);
                this.Hide();
            }
            else
            {
                MessageBox.Show("ไม่พบข้อมูล ใบส่งของที่ต้องการ", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

        }

        private void setSearchDataDO()
        {
            DateTime dateMainForm = DateTime.Parse(mainForm.getdtDate());

            try
            {
                // แสดงเฉพาะ DO ของเหมืองตัวเอง: delivery_order.comp_code (= k2m mine_code = Django DeliveryOrder.comp_code)
                // เทียบกับ base_api id = 2 comp_code (ตารางเต็มดู DeliveryOrderMine.cs)
                DeliveryOrderMine.EnsureCompCodeColumn(dl);
                string ownMine = DeliveryOrderMine.GetOwnMineCode(dl);

                dl.connect();

                StringBuilder sql = new StringBuilder();
                // qty_rem = plan จำนวนหิน - จำนวนหินชั่งแล้ว
                // has_customer / has_stone = รหัสในใบส่งของมีในฐานข้อมูลเครื่องนี้ไหม (1/0) เงื่อนไขเดียวกับ MainForm.getCustomerNameFromDbById / getStoneTypeNameFromDbById
                sql.Append("SELECT d.*, COALESCE(d.qty, 0) - COALESCE(d.qty_tot, 0) AS qty_rem, ");
                sql.Append("CASE WHEN EXISTS (SELECT 1 FROM public.base_customer c WHERE c.รหัสลูกค้า = TRIM(d.customer_code)) THEN 1 ELSE 0 END AS has_customer, ");
                sql.Append("CASE WHEN EXISTS (SELECT 1 FROM public.base_stone_type s WHERE s.รหัสหิน = TRIM(d.product_code)) THEN 1 ELSE 0 END AS has_stone ");
                sql.Append("FROM public.delivery_order d WHERE ");

                if (cbbSearchDO.SelectedIndex == 1)
                {
                    // ยังไม่สำเร็จ
                    sql.Append("(car_company_rem > 0 OR car_customer_rem > 0) ");
                    sql.Append("AND status = 'open' AND ");
                }
                else if (cbbSearchDO.SelectedIndex == 2)
                {
                    // สำเร็จแล้ว
                    sql.Append("(car_company_rem <= 0 AND car_customer_rem <= 0) ");
                    sql.Append("AND status = 'open' AND ");
                }
                else if (cbbSearchDO.SelectedIndex == 3)
                {
                    // ยกเลิก
                    sql.Append("status = 'cancel' AND ");
                }

                // กรณี index = 0 (ทั้งหมด) จะไม่เพิ่มเงื่อนไข status

                sql.Append("delivery_date = ? ");
                sql.Append("AND comp_code = ? ");
                sql.Append("ORDER BY doc_no");

                using (OdbcCommand cmd = new OdbcCommand(sql.ToString(), dl.sqlConn()))
                {
                    cmd.Parameters.Add("delivery_date", OdbcType.Date).Value = dateMainForm;
                    cmd.Parameters.AddWithValue("comp_code", ownMine);

                    using (OdbcDataAdapter adt = new OdbcDataAdapter(cmd))
                    {
                        DataTable dt = new DataTable();
                        adt.Fill(dt);
                        SaleOrderReportData.AddTotalColumns(dt);
                        SaleOrderReportData.AddOrderListColumns(dt);
                        showOrders(dt);
                        showDoMissingWarn(dt);
                        loadSaleOrderTotals(dt, dateMainForm);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                dl.close();
            }
        }

        private void dgvDO_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0)
                return; // หัวตาราง
            prepareDataDOToMainForm();
        }

        private void btSelect_Click(object sender, EventArgs e)
        {
            prepareDataDOToMainForm();
        }

        private void btSearchDO_Click(object sender, EventArgs e)
        {
            setSearchDataDO();
        }
    }


}
