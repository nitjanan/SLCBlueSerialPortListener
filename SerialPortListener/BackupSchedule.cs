using System;

namespace SerialPortListener
{
    // รอบสำรองข้อมูลอัตโนมัติ : ทุก 2 ชั่วโมง ตั้งแต่ชั่วโมงเริ่มถึงชั่วโมงสิ้นสุด
    public static class BackupSchedule
    {
        public const int EveryHours = 2;
        public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

        // รอบล่าสุดของวันนี้ที่ถึงเวลาแล้ว ; ยังไม่ถึงรอบแรก = null
        public static DateTime? LatestRound(DateTime now, int startHour, int endHour)
        {
            DateTime? round = null;
            for (int hour = startHour; hour <= endHour && hour <= now.Hour; hour += EveryHours)
                round = now.Date.AddHours(hour);
            return round;
        }

        // รอบที่ขาดไป (เครื่องปิด / ไม่สำเร็จ) ทำให้ทันทีที่ทำได้ ; ไม่สำเร็จเว้นช่วงก่อนลองใหม่
        public static bool IsDue(DateTime now, int startHour, int endHour, DateTime? lastSuccess, DateTime? lastError)
        {
            DateTime? round = LatestRound(now, startHour, endHour);
            if (round == null || (lastSuccess >= round && lastSuccess <= now))
                return false;
            return lastError == null || lastError > now || now - lastError >= RetryAfter;
        }
    }
}
