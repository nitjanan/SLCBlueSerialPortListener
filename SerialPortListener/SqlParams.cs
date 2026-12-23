using System.Collections.Generic;
using System.Data.Odbc;

namespace SerialPortListener
{
    // เก็บค่าของคำสั่ง SQL ที่ต่อเป็นข้อความยาว ๆ : Add คืน "?" แล้ว Bind ใส่ค่าให้ OdbcCommand
    // ต้องเรียก Add ตามลำดับที่ ? ปรากฏใน SQL (ODBC จับคู่ตามลำดับ)
    public class SqlParams
    {
        private readonly List<string> values = new List<string>();

        public IReadOnlyList<string> Values { get { return values; } }

        public string Add(string value)
        {
            values.Add(value ?? "");
            return "?";
        }

        // ค่าว่าง = NULL เหมือน MainForm.CheckText
        public string AddOrNull(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "NULL" : Add(value.Trim());
        }

        public void Bind(OdbcCommand command)
        {
            foreach (string value in values)
                command.Parameters.AddWithValue("", value);
        }
    }
}
