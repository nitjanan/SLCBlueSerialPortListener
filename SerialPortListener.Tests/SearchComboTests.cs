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
    }
}
