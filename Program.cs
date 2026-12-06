using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace fmrkbremove
{
    internal static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (!Form1.IsWin11_24H2_OrNewer())
            {
                Form1.ShowUnsupportedOsError();
                return;
            }

            Application.Run(new Form1());
        }
    }
}
