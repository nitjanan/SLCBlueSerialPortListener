using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SerialPortListener
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            // ตัวสำรองข้อมูลเบื้องหลัง : ไม่มีหน้าจอ ไม่แตะส่วนอื่นของโปรแกรม
            if (args.Length == 2 && args[0] == BackupAgent.Argument)
            {
                BackupAgent.Run(args[1]);
                return;
            }
            RunProgram();
        }

        // แยก method : ตัวสำรองข้อมูลรันจากไฟล์ exe ไฟล์เดียว ต้องไม่โหลด dll ของหน้าจอ
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunProgram()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            RunStartupMigration();
            Task.Run(() => BackupAgent.Start());

            Application.Run(new Login());
        }

        // Runs the Krabi STP mode DB migration once before any form is shown.
        // Non-fatal on failure - see MigrationRunner.
        static void RunStartupMigration()
        {
            Datalayer dl = new Datalayer();
            try
            {
                dl.connect();
                MigrationRunner.RunKrabiStpMigration(dl.sqlConn());
                MigrationRunner.RunWeightMirrorMigration(dl.sqlConn());
            }
            finally
            {
                dl.close();
            }
        }
    }
}
