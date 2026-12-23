using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace SerialPortListener
{
    // ช่องพิมพ์ที่เสนอรายการให้เลือก แต่ไม่แก้ข้อความที่พิมพ์เอง
    // ไม่ใช้ ComboBox เพราะตอนรายการปิด Windows เลือกแถวที่ขึ้นต้นตรงกันให้เอง :
    // ข้อความเปลี่ยน และโปรแกรมล้มเมื่อรายการถูกล้างไปแล้ว
    [System.ComponentModel.DesignerCategory("Code")]
    public class SuggestBox : UserControl
    {
        private const int MaxRows = 10;

        private readonly TextBox box = new TextBox { Dock = DockStyle.Fill };
        private readonly Button arrow = new Button { Dock = DockStyle.Right, Width = 24, Text = "▾", TabStop = false };
        private readonly ListBox list = new ListBox { Visible = false, IntegralHeight = false, TabStop = false };
        private List<string> choices = new List<string>();
        private bool wanted;   // ผู้ใช้ต้องการเห็นรายการ (รายการอาจยังโหลดไม่เสร็จ)
        private bool showAll;  // เปิดจากลูกศร : ไม่กรองตามข้อความ
        private bool settingText;

        public SuggestBox()
        {
            Controls.Add(box);
            Controls.Add(arrow);

            box.TextChanged += (s, e) => { if (!settingText) Open(false); };
            box.Click += (s, e) => { if (box.Text == "") Open(true); };
            arrow.Click += (s, e) =>
            {
                bool open = list.Visible;
                box.Focus();
                if (open) CloseList(); else Open(true);
            };
            list.MouseUp += (s, e) =>
            {
                int row = list.IndexFromPoint(e.Location);
                if (row >= 0 && row < list.Items.Count)
                    Pick(row);
            };
            box.LostFocus += CloseWhenFocusLeaves;
            arrow.LostFocus += CloseWhenFocusLeaves;
            list.LostFocus += CloseWhenFocusLeaves;
        }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public override string Text
        {
            get { return box.Text; }
            set
            {
                settingText = true;
                box.Text = value;
                settingText = false;
            }
        }

        public void SetChoices(List<string> values)
        {
            choices = values;
            if (wanted)
                ShowList();
        }

        private void Open(bool all)
        {
            wanted = true;
            showAll = all;
            ShowList();
        }

        private void ShowList()
        {
            List<string> found = SaleOrderReportData.MatchSaleOrders(choices, showAll ? "" : box.Text);
            if (found.Count == 0 || Parent == null)
            {
                list.Visible = false;
                return;
            }

            if (list.Parent != Parent)
                Parent.Controls.Add(list);
            list.Font = Font;
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(found.ToArray());
            list.EndUpdate();
            list.SetBounds(Left, Bottom, Width, Math.Min(found.Count, MaxRows) * list.ItemHeight + 6);
            list.BringToFront();
            list.Visible = true;
        }

        private void CloseList()
        {
            wanted = false;
            list.Visible = false;
        }

        private void Pick(int row)
        {
            Text = list.Items[row].ToString();
            box.Focus();
            box.SelectionStart = box.TextLength;
            CloseList();
        }

        // รอให้ focus ย้ายเสร็จก่อน : คลิกในรายการหรือลูกศรไม่ถือว่าออกจากช่อง
        private void CloseWhenFocusLeaves(object sender, EventArgs e)
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            BeginInvoke((Action)(() =>
            {
                if (!ContainsFocus && !list.Focused)
                    CloseList();
            }));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Down && !list.Visible)
            {
                Open(box.Text == "");
                return true;
            }
            if (list.Visible)
            {
                int row = list.SelectedIndex;
                switch (keyData)
                {
                    case Keys.Down:
                        list.SelectedIndex = Math.Min(row + 1, list.Items.Count - 1);
                        return true;
                    case Keys.Up:
                        list.SelectedIndex = Math.Max(row - 1, 0);
                        return true;
                    case Keys.Enter:
                        if (row >= 0) Pick(row); else CloseList();
                        return true;
                    case Keys.Escape:
                        CloseList();
                        return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Height != box.PreferredHeight)
                Height = box.PreferredHeight;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                list.Dispose();
            base.Dispose(disposing);
        }
    }
}
