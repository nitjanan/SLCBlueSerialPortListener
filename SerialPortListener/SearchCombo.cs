using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Forms;

namespace SerialPortListener
{
    // ค้นหาใน ComboBox ที่มีรายการมาก (ลูกค้า ฯลฯ) ใช้ร่วมกันทุกหน้า
    public static class SearchCombo
    {
        private const int MaxFound = 200;
        private const int VisibleRows = 12;

        private static readonly string[] Titles = { "บริษัท", "นางสาว", "บจก", "หจก", "คุณ", "นาย", "นาง" };

        // พิมพ์หลายคำ สลับลำดับได้ ทุกคำต้องเจอ ; ไม่สนตัวพิมพ์ ช่องว่าง ขีด จุด และวรรณยุกต์
        // ชื่อที่ตรงทั้งชื่ออยู่บนสุด ตามด้วยรหัสหรือชื่อที่ขึ้นต้นด้วยคำแรก ; ข้อความว่าง = ทั้งหมด
        public static List<string> Match(IEnumerable<string> choices, string text)
        {
            string[] words = (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .Select(Key).Where(w => w != "").ToArray();
            if (words.Length == 0)
                return string.IsNullOrWhiteSpace(text) ? choices.ToList() : new List<string>();

            var first = new List<string>();
            var rest = new List<string>();
            foreach (string choice in choices)
            {
                string key = ChoiceKey(choice);
                if (words.All(w => key.IndexOf(w, StringComparison.Ordinal) >= 0))
                    (StartsWith(key, words[0]) ? first : rest).Add(choice);
            }
            first.AddRange(rest);
            string exact = Exact(first, text);
            if (exact != null)
            {
                first.Remove(exact);
                first.Insert(0, exact);
            }
            return first;
        }

        // รายการที่ตรงกับข้อความทั้งชื่อ (เช่น "หินผุ" ไม่ใช่ "หินผุ(ดิน)") ; ไม่มีหรือไม่รู้ว่าอันไหน = null
        public static string Exact(IEnumerable<string> choices, string text)
        {
            string key = Key(text ?? "");
            if (key == "")
                return null;
            List<string> same = choices.Where(c => ChoiceKey(c) == key).Distinct().ToList();
            return same.Count == 1 ? same[0] : same.FirstOrDefault(c => c == text.Trim());
        }

        // key = "รหัส:ชื่อ"
        private static bool StartsWith(string key, string word)
        {
            if (key.StartsWith(word, StringComparison.Ordinal))
                return true;
            string name = key.Substring(key.IndexOf(':') + 1);
            if (name.StartsWith(word, StringComparison.Ordinal))
                return true;
            string title = Titles.FirstOrDefault(t => name.StartsWith(t, StringComparison.Ordinal));
            return title != null && string.CompareOrdinal(name, title.Length, word, 0, word.Length) == 0;
        }

        // จำไว้เพราะรายการเดิมถูกค้นซ้ำทุกครั้งที่กดแป้น
        private static readonly Dictionary<string, string> keys = new Dictionary<string, string>();

        private static string ChoiceKey(string choice)
        {
            string key;
            if (!keys.TryGetValue(choice, out key))
                keys[choice] = key = Key(choice);
            return key;
        }

        private static string Key(string text)
        {
            var key = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '.' || c == '(' || c == ')')
                    continue;
                if (c >= '\u0E47' && c <= '\u0E4C') // ไม้ไต่คู้ วรรณยุกต์ และการันต์
                    continue;
                key.Append(char.ToLowerInvariant(c));
            }
            return key.Replace("\u0E4D\u0E32", "\u0E33") // นิคหิต + อา = สระอำ
                .Replace("\u0E40\u0E40", "\u0E41").ToString(); // เ สองตัว = แ
        }

        private static readonly ConditionalWeakTable<ComboBox, Popup> popups = new ConditionalWeakTable<ComboBox, Popup>();

        // เรียกจาก TextUpdate : แสดงรายการที่ตรงกับข้อความที่พิมพ์
        public static void Filter(ComboBox cb, List<string> all)
        {
            if (cb.DroppedDown)
            {
                // เปิดรายการทั้งหมดค้างไว้แล้วพิมพ์ : ปิดแล้ว Windows เลือกแถวให้เอง จึงต้องคืนข้อความ
                string text = cb.Text;
                int caret = cb.SelectionStart;
                cb.DroppedDown = false;
                if (cb.Text != text)
                {
                    cb.SelectedIndex = -1;
                    cb.Text = text;
                }
                cb.Select(Math.Min(caret, text.Length), 0);
            }
            popups.GetValue(cb, c => new Popup(c)).Search(all);
        }

        // ช่องที่รายการอยู่ใน ComboBox เอง (อาจเป็น object ที่มีรหัส)
        public static void Filter(ComboBox cb)
        {
            Filter(cb, cb.Items.Cast<object>().Select(i => i.ToString()).ToList());
        }

        // เรียกต้น Leave : เลือกแถวที่เลื่อนไว้ หรือรายเดียวที่เจอ ก่อนอ่านค่า
        public static void Finish(ComboBox cb)
        {
            Popup popup;
            if (popups.TryGetValue(cb, out popup))
                popup.Finish();
        }

        // รายการใต้ช่อง แทนรายการของ ComboBox ซึ่งเปิดช้า กระพริบ และแก้ข้อความที่พิมพ์
        // ไม่รับ focus : พิมพ์ต่อในช่องได้ตลอด ; รายการใน ComboBox ไม่ถูกแตะ กดลูกศรยังเห็นทั้งหมด
        private class Popup : Form
        {
            private readonly ComboBox cb;
            private readonly PickList list = new PickList();
            // ให้ตัวอักษรขึ้นก่อน แล้วค้นครั้งเดียวเมื่อพิมพ์ติดกันหลายตัว
            private readonly Timer delay = new Timer { Interval = 60 };
            private Form owner;
            private List<string> all;
            private string searchText; // ข้อความที่พิมพ์ล่าสุด

            public Popup(ComboBox cb)
            {
                this.cb = cb;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                MinimumSize = new System.Drawing.Size(1, 1);
                Controls.Add(list);

                delay.Tick += (s, e) => SearchNow();
                list.Picked += Pick;
                cb.KeyDown += OnKeyDown;
                cb.MouseWheel += OnWheel;
                cb.DropDown += (s, e) => HideList();
                cb.LostFocus += (s, e) =>
                {
                    // รอให้ Leave เรียก Finish ก่อน
                    if (cb.IsHandleCreated && !cb.IsDisposed)
                        cb.BeginInvoke((Action)(() => { if (!cb.Focused) HideList(); }));
                };
                cb.VisibleChanged += (s, e) => HideList();
                cb.Disposed += (s, e) =>
                {
                    delay.Dispose();
                    Dispose();
                };
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams p = base.CreateParams;
                    p.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                    return p;
                }
            }

            public void Search(List<string> choices)
            {
                all = choices;
                searchText = cb.Text;
                delay.Stop();
                delay.Start();
            }

            private void SearchNow()
            {
                if (!delay.Enabled)
                    return;
                delay.Stop();
                if (cb.Text == searchText) // ไม่ตรง = โปรแกรมเปลี่ยนค่าไปแล้ว
                    ShowFound(searchText == "" ? new List<string>() : Match(all, searchText).Take(MaxFound).ToList());
            }

            private void ShowFound(List<string> found)
            {
                if (found.Count == 0)
                {
                    HideList();
                    return;
                }

                list.Font = cb.Font;
                if (found.SequenceEqual(list.Items.Cast<string>()))
                {
                    list.ClearSelected();
                    list.TopIndex = 0;
                }
                else
                {
                    list.BeginUpdate();
                    list.Items.Clear();
                    list.Items.AddRange(found.ToArray());
                    list.EndUpdate();
                }

                Place(Math.Min(found.Count, VisibleRows) * list.ItemHeight + 2);
                if (!Visible)
                {
                    Watch(cb.FindForm());
                    Show(owner);
                }
            }

            private void Place(int height)
            {
                System.Drawing.Rectangle box = cb.RectangleToScreen(cb.ClientRectangle);
                System.Drawing.Rectangle screen = Screen.FromControl(cb).WorkingArea;
                int top = box.Bottom + height > screen.Bottom && box.Top - height >= screen.Top ? box.Top - height : box.Bottom;
                SetBounds(box.Left, top, cb.Width, height);
                list.SetBounds(0, 0, cb.Width, height);
            }

            // หน้าต่างหลักย้ายหรือถูกสลับไปโปรแกรมอื่น : ปิดรายการ
            private void Watch(Form form)
            {
                if (owner == form)
                    return;
                owner = form;
                owner.Move += (s, e) => HideList();
                owner.Resize += (s, e) => HideList();
                owner.Deactivate += (s, e) => HideList();
            }

            private void HideList()
            {
                delay.Stop();
                if (Visible)
                    Hide();
            }

            public void Finish()
            {
                SearchNow(); // พิมพ์แล้วออกจากช่องทันที
                int row = !Visible ? -1 : list.SelectedIndex >= 0 ? list.SelectedIndex : list.Items.Count == 1 ? 0 : -1;
                // เฉพาะข้อความที่พิมพ์เอง : ข้อความที่โปรแกรมใส่ (เช่นจากใบส่งของ) ห้ามเลือกแถวให้
                bool typed = searchText != null && searchText == cb.Text;
                searchText = null;
                string exact = row < 0 && typed ? Exact(all, cb.Text) : null;
                if (row >= 0)
                    Pick(row);
                else if (exact != null)
                    Pick(exact);
                else
                    HideList();
            }

            private void Pick(int row)
            {
                Pick(list.Items[row].ToString());
            }

            private void Pick(string choice)
            {
                HideList();
                int index = cb.Items.Cast<object>().ToList().FindIndex(i => i.ToString() == choice);
                if (index >= 0)
                    cb.SelectedIndex = index;
                cb.Text = choice;
                cb.Select(choice.Length, 0);
            }

            private void OnKeyDown(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter)
                    SearchNow();
                if (!Visible)
                    return;
                int row = list.SelectedIndex;
                switch (e.KeyCode)
                {
                    case Keys.Down: row++; break;
                    case Keys.Up: row--; break;
                    case Keys.PageDown: row += VisibleRows - 1; break;
                    case Keys.PageUp: row -= VisibleRows - 1; break;
                    case Keys.Enter: Finish(); Eat(e); return;
                    case Keys.Escape: HideList(); Eat(e); return;
                    default: return;
                }
                list.SelectedIndex = Math.Max(0, Math.Min(row, list.Items.Count - 1));
                Eat(e);
            }

            private static void Eat(KeyEventArgs e)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }

            private void OnWheel(object sender, MouseEventArgs e)
            {
                if (!Visible)
                    return;
                list.TopIndex = Math.Max(0, list.TopIndex - Math.Sign(e.Delta) * 3);
                ((HandledMouseEventArgs)e).Handled = true;
            }
        }

        // คลิกแล้วเลือกทันทีโดยไม่แย่ง focus จากช่องที่พิมพ์
        private class PickList : ListBox
        {
            public event Action<int> Picked;

            public PickList()
            {
                IntegralHeight = false;
                BorderStyle = BorderStyle.FixedSingle;
                TabStop = false;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x21) // WM_MOUSEACTIVATE
                {
                    m.Result = (IntPtr)3; // MA_NOACTIVATE
                    return;
                }
                if (m.Msg == 0x201 || m.Msg == 0x203) // WM_LBUTTONDOWN, WM_LBUTTONDBLCLK
                {
                    int xy = unchecked((int)m.LParam.ToInt64());
                    int row = IndexFromPoint((short)xy, (short)(xy >> 16));
                    if (row >= 0 && row < Items.Count)
                        Picked(row);
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
