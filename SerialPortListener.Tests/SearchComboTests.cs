using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SerialPortListener.Tests
{
    [TestClass]
    public class SearchComboTests
    {
        private static readonly List<string> Customers = new List<string>
        {
            "01-V-001 : การไฟฟ้าแห่งประเทศไทย",
            "05-V-007 : บจก.โฮมเมท 18",
            "05-V-100 : บจก.รุ่งอนันต์",
            "07-V-264 : คุณอนันต์  ช่วยสี",
        };

        private static string Codes(string text)
        {
            return string.Join(",", SearchCombo.Match(Customers, text).Select(c => c.Substring(0, 8)));
        }

        [TestMethod]
        public void Code_IgnoresCaseDashAndSpace()
        {
            foreach (string text in new[] { "07-V-264", "07-v-264", "07v264", "07 V 264", "v-264", " 264 " })
                Assert.AreEqual("07-V-264", Codes(text), text);
        }

        [TestMethod]
        public void Name_WordsInAnyOrder_IgnoresSpacesAndToneMarks()
        {
            foreach (string text in new[] { "อนันต์ ช่วยสี", "ช่วยสี อนันต์", "อนันต์ช่วย", "ชวยสี", "07 ช่วย" })
                Assert.AreEqual("07-V-264", Codes(text), text);
            Assert.AreEqual("05-V-007", Codes("โฮมเมท18"));
        }

        [TestMethod]
        public void NameStartingWithText_ComesFirst_TitleIgnored()
        {
            Assert.AreEqual("07-V-264,05-V-100", Codes("อนันต์"));
        }

        [TestMethod]
        public void Blank_ReturnsAll_NoMatch_ReturnsNone()
        {
            Assert.AreEqual(4, SearchCombo.Match(Customers, " ").Count);
            Assert.AreEqual(4, SearchCombo.Match(Customers, null).Count);
            Assert.AreEqual("", Codes("ไม่มีคนนี้"));
            Assert.AreEqual("", Codes("อนันต์ ไม่มี"));
            Assert.AreEqual("", Codes("-"));
        }

        private static readonly List<string> Stones = new List<string>
        {
            "หินผุ(ดิน)", "หินใหญ่กองสต็อก", "เเร่ก้อน(Board)", "หินผุ", "แร่ยิปซั่ม", "หิน 3/4", "โรงโม่ 10", "โรงโม่ 1", "กองสต๊อก",
        };

        [TestMethod]
        public void ExactName_ComesFirst()
        {
            Assert.AreEqual("หินผุ", SearchCombo.Match(Stones, "หินผุ")[0]);
            Assert.AreEqual("โรงโม่ 1", SearchCombo.Match(Stones, "โรงโม่1")[0]);
        }

        [TestMethod]
        public void Spelling_ShortVowelMarkAndDoubleSaraE_AreIgnored()
        {
            Assert.AreEqual("กองสต๊อก,หินใหญ่กองสต็อก", string.Join(",", SearchCombo.Match(Stones, "กองสต็อก")));
            Assert.AreEqual(2, SearchCombo.Match(Stones, "แร่").Count);
        }

        [TestMethod]
        public void Exact_FindsWholeCodeOrWholeName()
        {
            var scoops = new[] { "76TK : ธงชัย อ่อนแอ่น", "EDTK : ธงชัย", "27TK : ปราณี  ด้วงดำ", "027T : สมชาย", "1T : สมชาย" };
            Assert.AreEqual("EDTK : ธงชัย", SearchCombo.Exact(scoops, "ธงชัย"));
            Assert.AreEqual("027T : สมชาย", SearchCombo.Exact(scoops, "027t"));
            Assert.AreEqual("27TK : ปราณี  ด้วงดำ", SearchCombo.Match(scoops, "27tk")[0]);
            Assert.IsNull(SearchCombo.Exact(scoops, "27T"));
            Assert.IsNull(SearchCombo.Exact(scoops, "สมชาย")); // ชื่อซ้ำ ไม่รู้ว่าคนไหน
        }

        [TestMethod]
        public void Exact_FindsWholeNameOnly()
        {
            Assert.AreEqual("หินผุ", SearchCombo.Exact(Stones, "หินผุ"));
            Assert.AreEqual("โรงโม่ 1", SearchCombo.Exact(Stones, " โรงโม่1 "));
            Assert.IsNull(SearchCombo.Exact(Stones, "หิน"));
            Assert.IsNull(SearchCombo.Exact(Stones, ""));
            Assert.IsNull(SearchCombo.Exact(new[] { "ก-1", "ก 1" }, "ก1")); // ไม่รู้ว่าอันไหน
            Assert.AreEqual("ก 1", SearchCombo.Exact(new[] { "ก-1", "ก 1" }, "ก 1"));
        }
    }
}
