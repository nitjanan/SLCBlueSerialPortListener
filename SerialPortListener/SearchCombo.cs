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
        private const int MaxRows = 200; // ใส่ทั้งหลายพันแถวทุกครั้งที่กดแป้นทำให้พิมพ์ช้า

        private static readonly string[] Titles = { "บริษัท", "นางสาว", "บจก", "หจก", "คุณ", "นาย", "นาง" };

        // พิมพ์หลายคำ สลับลำดับได้ ทุกคำต้องเจอ ; ไม่สนตัวพิมพ์ ช่องว่าง ขีด จุด และวรรณยุกต์
        // รหัสหรือชื่อที่ขึ้นต้นด้วยคำแรกอยู่บน ; ข้อความว่าง = ทั้งหมด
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
                string key = Key(choice);
                if (words.All(w => key.IndexOf(w, StringComparison.Ordinal) >= 0))
                    (StartsWith(key, words[0]) ? first : rest).Add(choice);
            }
            first.AddRange(rest);
            return first;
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

        private static string Key(string text)
        {
            var key = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '.' || c == '(' || c == ')')
                    continue;
                if (c >= '\u0E48' && c <= '\u0E4C') // วรรณยุกต์และการันต์
                    continue;
                key.Append(char.ToLowerInvariant(c));
            }
            return key.Replace("\u0E4D\u0E32", "\u0E33").ToString(); // นิคหิต + อา = สระอำ
        }

        private class State
        {
            public string Typed;                       // ข้อความที่พิมพ์ ขณะรายการเปิดและยังไม่ได้เลือก ; null = ไม่มี
            public List<string> Found;                 // รายการที่กรองไว้
            public List<string> All;
            public bool Busy;
        }

        private static readonly ConditionalWeakTable<ComboBox, State> states = new ConditionalWeakTable<ComboBox, State>();

        // เรียกจาก TextUpdate : แสดงรายการที่ตรงกับข้อความที่พิมพ์
        public static void Filter(ComboBox cb, List<string> all)
        {
            State state;
            if (!states.TryGetValue(cb, out state))
            {
                state = new State();
                states.Add(cb, state);
                Attach(cb, state);
            }

            string text = cb.Text;
            int caret = cb.SelectionStart;
            List<string> found = Match(all, text);
            state.Busy = true;
            try
            {
                if (found.Count == 0)
                {
                    // ปิดก่อนเปลี่ยนรายการ : ปิดตอนรายการว่าง Windows จะทำให้โปรแกรมล้ม
                    cb.DroppedDown = false;
                    if (cb.Items.Count != all.Count)
                        Fill(cb, all);
                    state.Typed = null;
                    state.Found = null;
                }
                else
                {
                    state.All = all;
                    state.Found = found.Count == all.Count ? found : found.Take(MaxRows).ToList();
                    if (cb.Items.Count != all.Count || state.Found.Count != all.Count)
                        Fill(cb, state.Found);
                    cb.DroppedDown = true;
                    Cursor.Current = Cursors.Default; // เปิดรายการแล้วเมาส์หาย
                    state.Typed = text;
                }
                Restore(cb, text, caret);
            }
            finally
            {
                state.Busy = false;
            }
        }

        // เรียกต้น Leave : ปิดรายการให้ข้อความนิ่งก่อนอ่านค่า
        public static void Finish(ComboBox cb)
        {
            if (cb.DroppedDown)
                cb.DroppedDown = false;
        }

        private static void Attach(ComboBox cb, State state)
        {
            cb.SelectionChangeCommitted += (s, e) =>
            {
                if (cb.SelectedIndex >= 0) // กด Enter โดยไม่ได้เลือกแถวก็มาที่นี่
                    state.Typed = null;
            };
            cb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown)
                    state.Typed = null; // เลื่อนเลือกเองแล้ว
            };
            cb.DropDownClosed += (s, e) =>
            {
                if (state.Busy || state.Typed == null)
                    return;
                // Windows เลือกแถวแรกที่ขึ้นต้นตรงกันให้เอง : ใช้เฉพาะเมื่อเจอรายเดียว ไม่งั้นคืนข้อความที่พิมพ์
                string typed = state.Typed;
                state.Typed = null;
                if (typed.Trim() != "" && state.Found.Count == 1 && cb.Items.Count == 1)
                {
                    cb.SelectedIndex = 0;
                    cb.SelectionStart = cb.Text.Length;
                }
                else
                {
                    Restore(cb, typed, typed.Length);
                    // Enter โดยไม่ได้เลือกแถว : Windows ล้างข้อความหลังจากนี้
                    cb.BeginInvoke((Action)(() =>
                    {
                        if (cb.Focused && !cb.DroppedDown && cb.Text == "")
                            Restore(cb, typed, typed.Length);
                    }));
                }
            };
            cb.DropDown += (s, e) =>
            {
                // กดลูกศรเปิดเอง หลังค้นครั้งก่อน : แสดงทั้งหมด (หน้าอื่นอาจเปลี่ยนรายการเองแล้ว ไม่ยุ่ง)
                if (state.Busy || state.Found == null || cb.Items.Count != state.Found.Count ||
                    cb.Items.Count == state.All.Count || !Equals(cb.Items[0], state.Found[0]))
                    return;
                string text = cb.Text;
                Fill(cb, state.All);
                state.Found = null;
                cb.Text = text;
            };
        }

        private static void Fill(ComboBox cb, List<string> items)
        {
            cb.BeginUpdate();
            cb.Items.Clear();
            cb.Items.AddRange(items.ToArray());
            cb.EndUpdate();
        }

        private static void Restore(ComboBox cb, string text, int caret)
        {
            if (cb.Text != text)
            {
                cb.SelectedIndex = -1;
                cb.Text = text;
            }
            cb.Select(Math.Min(caret, text.Length), 0);
        }
    }
}
