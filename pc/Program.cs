using System;
using System.Threading;
using System.Windows.Forms;

namespace CamLink
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "bobcam-single-instance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("bobcam ya está abierto.", "bobcam",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string host = args != null && args.Length > 0 ? args[0] : null;
                string token = args != null && args.Length > 1 ? args[1] : null;
                Application.Run(new MainForm(host, token));
                GC.KeepAlive(mutex);
            }
        }
    }
}
