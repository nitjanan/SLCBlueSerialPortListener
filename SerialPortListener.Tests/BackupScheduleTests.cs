using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SerialPortListener.Tests
{
    [TestClass]
    public class BackupScheduleTests
    {
        private static DateTime At(int hour, int minute = 0)
        {
            return new DateTime(2026, 12, 23, hour, minute, 0);
        }

        private static bool Due(DateTime now, DateTime? success, DateTime? error = null)
        {
            return BackupSchedule.IsDue(now, 8, 17, success, error);
        }

        [TestMethod]
        public void OncePerRound()
        {
            Assert.IsFalse(Due(At(7, 59), null));
            Assert.IsTrue(Due(At(8), At(16).AddDays(-1)));
            Assert.IsFalse(Due(At(8, 1), At(8)));
            Assert.IsFalse(Due(At(9, 59), At(8)));
            Assert.IsTrue(Due(At(10), At(8)));
        }

        [TestMethod]
        public void MissedRound_IsDoneLater_ButNotAfterMidnight()
        {
            Assert.IsTrue(Due(At(13, 25), At(8)));
            Assert.IsTrue(Due(At(20), At(14)));
            Assert.IsFalse(Due(At(20), At(16)));
            Assert.IsFalse(Due(At(0, 30), At(14).AddDays(-1)));
        }

        [TestMethod]
        public void Failure_RetriesAfterFiveMinutes()
        {
            Assert.IsFalse(Due(At(10, 4), At(8), At(10)));
            Assert.IsTrue(Due(At(10, 5), At(8), At(10)));
        }

        [TestMethod]
        public void ClockMovedBack_DoesNotStopBackups()
        {
            Assert.IsTrue(Due(At(10), At(12).AddYears(1), At(12).AddYears(1)));
        }
    }
}
