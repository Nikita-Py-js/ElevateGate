using System;
using System.IO;
using System.Windows;

namespace ElevateGate.Client
{
    public partial class IconSourceDialog : Window
    {
        private readonly string _exePath;
        public string SelectedSourcePath { get; private set; }

        public IconSourceDialog(string targetProgramPath)
        {
            InitializeComponent();
            _exePath = targetProgramPath;

            bool isExeAvailable = !string.IsNullOrWhiteSpace(_exePath)
                                  && _exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                  && File.Exists(_exePath);

            rbExe.IsEnabled = isExeAvailable;
            if (isExeAvailable)
            {
                txtExeSub.Text = _exePath;
                rbExe.IsChecked = true;
            }
            else
            {
                txtExeSub.Text = "Недоступно (выбран скрипт или файл не найден)";
                rbImageres.IsChecked = true;
            }
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);

            if (rbExe.IsChecked == true)
            {
                SelectedSourcePath = _exePath;
            }
            else if (rbShell32.IsChecked == true)
            {
                SelectedSourcePath = Path.Combine(sysDir, "SHELL32.dll");
            }
            else
            {
                SelectedSourcePath = Path.Combine(sysDir, "imageres.dll");
            }

            DialogResult = true;
        }
    }
}