using System;
using System.Collections.Generic;
using System.IO;

namespace SerialPortListener
{
    // ตั้งค่า "มองเห็นรายการชั่งเฉพาะ user ของตัวเอง" (ค่าเริ่มต้น = ไม่ติ๊ก)
    // เก็บแบบ Key=Value ในไฟล์ config เหมือน KrabiStpMode
    static class OwnWeightOnlySetting
    {
        private const string FileName = "config_ownweightonly.txt";
        private const string Key = "ShowOnlyOwnWeight";

        private static string ConfigPath
        {
            get { return Path.Combine(Utils.AppDataDir, FileName); }
        }

        private static bool? _cachedValue;

        public static bool IsEnabled
        {
            get
            {
                if (!_cachedValue.HasValue)
                    _cachedValue = Read();
                return _cachedValue.Value;
            }
        }

        private static bool Read()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                    return false;

                foreach (string line in File.ReadAllLines(ConfigPath))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0)
                        continue;
                    if (!string.Equals(line.Substring(0, idx).Trim(), Key, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool value;
                    return bool.TryParse(line.Substring(idx + 1).Trim(), out value) && value;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        public static bool Save(bool enabled)
        {
            try
            {
                if (!Directory.Exists(Utils.AppDataDir))
                    Directory.CreateDirectory(Utils.AppDataDir);

                File.WriteAllLines(ConfigPath, new List<string> { Key + "=" + enabled }.ToArray());
                _cachedValue = enabled;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
