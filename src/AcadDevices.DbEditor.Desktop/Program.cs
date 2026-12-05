using System;
using System.Windows.Forms;
using AcadDevices.Core;

namespace AcadDevices.DbEditor
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var editor = new DbEditorForm())
            {
                editor.StartPosition = FormStartPosition.CenterScreen;
                editor.ShowInTaskbar = true;
                if (args.Length != 0)
                {
                    try
                    {
                        editor.SetDatabase(new SqliteDatabase(args[0]));
                    }
                    catch (Exception error)
                    {
                        MessageBox.Show(error.Message, editor.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                Application.Run(editor);
            }
        }
    }
}
