using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ElevateGate.Shared;
using Microsoft.Win32;

namespace ElevateGate.Client
{
    public partial class MainWindow : Window
    {
        private ObservableCollection<ProgramItem> _programs = new ObservableCollection<ProgramItem>();
        private DispatcherTimer _toastTimer;

        public MainWindow()
        {
            InitializeComponent();
            dgPrograms.ItemsSource = _programs;
            Loaded += MainWindow_Loaded;
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent();

            txtCurrentUserName.Text = $"Пользователь: {identity.Name}";
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _toastTimer.Tick += (s, e) =>
            {
                ToastBorder.Visibility = Visibility.Collapsed;
                _toastTimer.Stop();
            };
        }

        private void ShowToast(string message, bool isError = false)
        {
            ToastText.Text = message;
            ToastBorder.Background = isError
                ? new SolidColorBrush(Color.FromRgb(231, 76, 60)) 
                : new SolidColorBrush(Color.FromRgb(46, 204, 113));

            ToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                txtCurrentUserSid.Text = $"SID: {user.Value}";
            }
            catch { txtCurrentUserSid.Text = "SID: Unknown"; }

            await RefreshListAsync();
        }

        private async Task RefreshListAsync()
        {
            var req = new PipeRequest { Command = "list_programs" };
            var resp = await SendRequestAsync(req);

            if (resp != null && resp.Success)
            {
                SetAuthorizedState(true, resp.IsAdmin);
                _programs.Clear();
                foreach (var p in resp.Programs)
                {
                    _programs.Add(new ProgramItem
                    {
                        Alias = p.Alias,
                        Path = p.Path,
                        ParamsString = "",
                        HashStatus = p.HasHash ? "Защищено (SHA-256)" : "Без проверки"
                    });
                }
            }
            else if (resp != null && resp.ErrorCode == "Unauthorized")
            {
                SetAuthorizedState(false);
                _programs.Clear();
            }
            else if (resp != null)
            {
                ShowToast("Ошибка получения списка: " + resp.Message, true);
            }
        }

        private void SetAuthorizedState(bool isAuthorized, bool isAdmin = false)
        {
            pnlUnauthorized.Visibility = isAuthorized ? Visibility.Collapsed : Visibility.Visible;

            // Запуск и создание ярлыков доступны всем авторизованным пользователям
            btnLaunch.IsEnabled = isAuthorized;
            btnShortcut.IsEnabled = isAuthorized;

            // Добавление и удаление — только администраторам
            btnDelete.IsEnabled = isAuthorized && isAdmin;
            grpAdd.IsEnabled = isAuthorized && isAdmin;

            if (isAuthorized)
            {
                statusDot.Fill = new SolidColorBrush(Color.FromRgb(46, 204, 113));
                txtStatus.Text = isAdmin
                    ? "Служба отвечает (Режим администратора)"
                    : "Служба отвечает (Режим пользователя — только запуск)";
            }
            else
            {
                statusDot.Fill = new SolidColorBrush(Color.FromRgb(244, 67, 54));
                txtStatus.Text = "Ошибка авторизации. Доступ запрещен.";
            }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                var result = MessageBox.Show($"Вы уверены, что хотите удалить '{selected.Alias}'?",
                    "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    var req = new PipeRequest { Command = "delete_program", Alias = selected.Alias };
                    var resp = await SendRequestAsync(req);

                    if (resp != null && resp.Success)
                    {
                        ShowToast($"Программа '{selected.Alias}' удалена.");
                        await RefreshListAsync();
                    }
                    else
                    {
                        ShowToast("Ошибка удаления: " + (resp?.Message ?? "Нет ответа"), true);
                    }
                }
            }
            else
            {
                ShowToast("Выберите программу для удаления.", true);
            }
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Filter = "Все поддерживаемые (*.exe;*.bat;*.cmd;*.ps1)|*.exe;*.bat;*.cmd;*.ps1|Исполняемые файлы (*.exe)|*.exe|Скрипты (*.bat;*.ps1)|*.bat;*.cmd;*.ps1|Все файлы (*.*)|*.*"
            };
            if (ofd.ShowDialog() == true)
                txtPath.Text = ofd.FileName;
        }

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtAlias.Text) || string.IsNullOrWhiteSpace(txtPath.Text))
            {
                ShowToast("Заполните Алиас и Путь.", true);
                return;
            }

            var allowedParams = new List<string>();
            if (!string.IsNullOrWhiteSpace(txtParams.Text))
            {
                foreach (var p in txtParams.Text.Split(','))
                {
                    if (!string.IsNullOrWhiteSpace(p)) allowedParams.Add(p.Trim());
                }
            }

            var req = new PipeRequest
            {
                Command = "add_program",
                Alias = txtAlias.Text.Trim(),
                NewPath = txtPath.Text.Trim(),
                NewAllowedParameters = allowedParams,
                CheckHash = chkCheckHash.IsChecked == true
            };

            var resp = await SendRequestAsync(req);
            if (resp != null && resp.Success)
            {
                ShowToast("Программа успешно добавлена!");
                txtAlias.Clear();
                txtPath.Clear();
                txtParams.Clear();
                await RefreshListAsync();
            }
            else
            {
                ShowToast("Ошибка добавления: " + (resp?.Message ?? "Нет ответа"), true);
            }
        }

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                var req = new PipeRequest { Command = "launch", Alias = selected.Alias };
                var resp = await SendRequestAsync(req);

                if (resp == null || !resp.Success)
                {
                    ShowToast("Ошибка запуска: " + (resp?.Message ?? "Нет ответа"), true);
                }
                else
                {
                    ShowToast($"Успешно запущено! PID: {resp.ProcessId}");
                }
            }
            else
            {
                ShowToast("Выберите программу из списка.", true);
            }
        }

        private void BtnShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string shortcutPath = Path.Combine(desktop, $"Запуск {selected.Alias}.lnk");
                string clientExe = System.Reflection.Assembly.GetExecutingAssembly().Location;

                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    var shortcut = shell.CreateShortcut(shortcutPath);
                    shortcut.TargetPath = clientExe;
                    shortcut.Arguments = $"--run \"{selected.Alias}\" --silent";
                    shortcut.Description = $"Запуск {selected.Alias} от имени администратора";
                    shortcut.Save();

                    ShowToast("Ярлык создан на рабочем столе.");
                }
                catch (Exception ex)
                {
                    ShowToast("Ошибка создания ярлыка: " + ex.Message, true);
                }
            }
            else
            {
                ShowToast("Выберите программу из списка.", true);
            }
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await RefreshListAsync();
        }

        private async Task<LaunchResponse> SendRequestAsync(PipeRequest req)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", "ElevateGatePipe", PipeDirection.InOut))
                {
                    await client.ConnectAsync(2000);
                    await PipeProtocol.WriteMessageAsync(client, req, CancellationToken.None);
                    return await PipeProtocol.ReadMessageAsync<LaunchResponse>(client, CancellationToken.None);
                }
            }
            catch (TimeoutException)
            {
                statusDot.Fill = new SolidColorBrush(Color.FromRgb(244, 67, 54));
                txtStatus.Text = "Служба ElevateGate не отвечает.";
                ShowToast("Служба ElevateGate не запущена или не отвечает.", true);
                return null;
            }
            catch (Exception ex)
            {
                ShowToast("Ошибка соединения: " + ex.Message, true);
                return null;
            }
        }

        private void CopyToClipboard(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            Clipboard.SetText(txtCurrentUserSid.Text);
            ShowToast("SID скопирован!", false);

        }
    }

    public class ProgramItem
    {
        public string Alias { get; set; }
        public string Path { get; set; }
        public string ParamsString { get; set; }
        public string HashStatus { get; set; }
    }
}