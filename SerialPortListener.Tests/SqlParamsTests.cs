using System.Data.Odbc;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SerialPortListener;

namespace SerialPortListener.Tests
{
    [TestClass]
    public class SqlParamsTests
    {
        [TestMethod]
        public void Add_KeepsTextOutOfSqlAndBindsInOrder()
        {
            var p = new SqlParams();
            string sql = "SET a = " + p.Add("A's '; DROP TABLE x; --") + " , b = " + p.Add(null);
            Assert.AreEqual("SET a = ? , b = ?", sql);

            var command = new OdbcCommand();
            p.Bind(command);
            CollectionAssert.AreEqual(new[] { "A's '; DROP TABLE x; --", "" },
                command.Parameters.Cast<OdbcParameter>().Select(x => (string)x.Value).ToArray());
        }

        [TestMethod]
        public void AddOrNull_BlankIsNullLiteralWithoutParameter()
        {
            var p = new SqlParams();
            Assert.AreEqual("NULL", p.AddOrNull("  "));
            Assert.AreEqual("?", p.AddOrNull(" 3260 "));
            CollectionAssert.AreEqual(new[] { "3260" }, p.Values.ToArray());
        }
    }
}
