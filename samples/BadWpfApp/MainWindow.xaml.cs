using System.Runtime.InteropServices;
using System.Windows;

namespace BadWpfApp
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            // Center on the primary screen.
            var area = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            Left = (area.Width - Width) / 2;
            Top = (area.Height - Height) / 2;
        }

        private Point CursorInDips()
        {
            GetCursorPos(out var p);
            double scale = GetDeviceCaps(GetDC(System.IntPtr.Zero), 88) / 96.0;
            return new Point(p.X / scale, p.Y / scale);
        }

        private double Legacy(double px) => px * 96 / 72; // dpi-lint-disable-line DPI033

        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern System.IntPtr GetDC(System.IntPtr hwnd);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(System.IntPtr hdc, int index);
        private struct POINT { public int X, Y; }
    }
}
