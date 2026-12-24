using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Devart.Data.PostgreSql;
using System.Data.Odbc;

namespace SerialPortListener
{
    public partial class Login : Form
    {
        Datalayer dl;
        public Login()
        {
            dl = new Datalayer();
            InitializeComponent();
            setDefault();
        }
        private void setDefault(){
            //sql find company
            OdbcCommand pgCommand = (OdbcCommand)dl.sqlConn().CreateCommand();
            pgCommand.CommandText = "SELECT * FROM public.base_company where base_company_id = 1 ";
            try
             {
                dl.connect();
                OdbcDataReader reader = pgCommand.ExecuteReader();
                while (reader.Read())
                {
                    Company.CompanyName  = reader["company_name"].ToString();
                    Company.Address = reader["address"].ToString();
                    Company.Telephone = reader["telephone"].ToString();
                    Company.Email = reader["email"].ToString();
                    Company.Code = reader["code"].ToString();
                }
            }
            catch (Exception)
            {
            }
            dl.close();

        }
        private void Login_Load(object sender, EventArgs e)
        {

        }

        private void label1_Click(object sender, EventArgs e)
        {

        }

        private DataTable findUser()
        {
            OdbcCommand pgCommand = (OdbcCommand)dl.sqlConn().CreateCommand();
            pgCommand.CommandText = "select username, firstname, password, permission, users_id from public.users where username = ? and password = ?";
            pgCommand.Parameters.AddWithValue("", tbUsername.Text.Trim());
            pgCommand.Parameters.AddWithValue("", Utils.hashPassword(tbPassword.Text));
            DataTable dt = new DataTable();
            dl.connect();
            try
            {
                new OdbcDataAdapter(pgCommand).Fill(dt);
            }
            finally
            {
                dl.close();
            }
            return dt;
        }

        private bool isLoggingIn = false;

        private async void button1_Click(object sender, EventArgs e)
        {
            if (isLoggingIn)
                return;

            try {
                DataTable dt = findUser();

                // ไม่พบในเครื่อง: อาจเป็นผู้ชั่งที่เพิ่ง เพิ่ม/แก้ไข บน web app (UserScale) แต่ยังไม่ได้ดึงลงเครื่อง
                // ดึง users จาก web app แล้วลองใหม่อีกครั้ง
                if (dt.Rows.Count != 1)
                {
                    isLoggingIn = true;
                    Cursor = Cursors.WaitCursor;
                    try
                    {
                        await UserScaleSync.PullAsync(dl);
                    }
                    catch (Exception)
                    {
                        // ออฟไลน์ / API ใช้ไม่ได้ ใช้ข้อมูลในเครื่องตามเดิม
                    }
                    finally
                    {
                        Cursor = Cursors.Default;
                        isLoggingIn = false;
                    }
                    dt = findUser();
                }

                if (dt.Rows.Count == 1)
                {

                    this.Hide();
                    String rUsername = dt.Rows[0][0].ToString();
                    String rFirstname = dt.Rows[0][1].ToString();
                    String rPassword = dt.Rows[0][2].ToString();
                    String rPermission = dt.Rows[0][3].ToString();
                    String rUserId = dt.Rows[0][4].ToString();
                    Globals.Username = rUsername;
                    Globals.Firstname = rFirstname;
                    Globals.Password = rPassword;
                    Globals.Permission = rPermission;
                    Globals.UserId = rUserId;
                    try
                    {
                        MainForm mf = new MainForm(rUsername, rFirstname);
                        mf.ShowDialog();
                    }
                    finally
                    {
                        Close(); // หน้านี้แค่ซ่อนอยู่ ไม่ปิดด้วย = โปรแกรมค้างเบื้องหลัง
                    }
                }
                else {
                    MessageBox.Show("username หรือ password ไม่ถูกต้อง", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

            }catch (Exception){
                
            }

                /*
                //sql find company
                OdbcCommand pgCommand = (OdbcCommand)dl.sqlConn().CreateCommand();
                pgCommand.CommandText = "select username, firstname, password, permission from public.users where username = '" + tbUsername.Text + "' and password = '" + Utils.hashPassword(tbPassword.Text) + "'";
                try
                {
                    dl.connect();
                    OdbcDataReader reader = pgCommand.ExecuteReader();
                    while (reader.Read())
                    {
                        this.Hide();
                        String rUsername = reader.GetString("username");
                        String rFirstname = reader.GetString("firstname");
                        String rPassword = reader.GetString("password");
                        String rPermission = reader.GetString("permission");
                        Globals.Username = rUsername;
                        Globals.Firstname = rFirstname;
                        Globals.Password = rPassword;
                        Globals.Permission = rPermission;
                        MainForm mf = new MainForm(rUsername, rFirstname);
                        mf.ShowDialog();
                    }
                }
                catch (Exception)
                {
                }
                dl.close();
                */
            }

        private void tbPassword_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == (char)Keys.Enter) {
                button1_Click(sender, e);
            }
        }
    }
}
