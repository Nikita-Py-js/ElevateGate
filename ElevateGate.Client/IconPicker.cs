using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace ElevateGate.Client
{
    public static class IconPicker
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int PickIconDlg(
            IntPtr hwndOwner,
            StringBuilder lpstrFile,
            int nMaxFile,
            ref int lpdwIconIndex);

        public static string PickIconFromSource(Window owner, string sourceFilePath)
        {
            var sb = new StringBuilder(sourceFilePath ?? string.Empty, 260);
            int iconIndex = 0;

            IntPtr hwnd = owner != null
                ? new WindowInteropHelper(owner).Handle
                : IntPtr.Zero;

            int result = PickIconDlg(hwnd, sb, sb.Capacity, ref iconIndex);
            if (result == 0)
                return null;

            string chosenPath = Environment.ExpandEnvironmentVariables(sb.ToString());
            return $"{chosenPath},{iconIndex}";
        }
    }
}