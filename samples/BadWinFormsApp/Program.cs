using System;
using System.Windows.Forms;

namespace BadWinFormsApp
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.Run(new MainForm());
        }

        private static float FontPixels(System.Drawing.Font font) => font.SizeInPoints * 96 / 72;
    }
}
