using ElevateGate.Shared;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;


namespace ElevateGate.Client
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<ProgramItem> _programs = new ObservableCollection<ProgramItem>();
        private readonly DispatcherTimer _toastTimer;
        private string _rawUserSid = string.Empty;

        public MainWindow()
        {
            InitializeComponent();
            txtVersion.Text = "ElevateGate v" + typeof(MainWindow).Assembly.GetName().Version.ToString(3);
            dgPrograms.ItemsSource = _programs;
            Loaded += MainWindow_Loaded;

            var identity = WindowsIdentity.GetCurrent();
            txtCurrentUserName.Text = identity.Name;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _toastTimer.Tick += (s, e) =>
            {
                ToastBorder.Visibility = Visibility.Collapsed;
                _toastTimer.Stop();
            };
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (viewPrograms == null || viewAdd == null || viewAbout == null)
                return;

            viewPrograms.Visibility = navPrograms.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            viewAdd.Visibility = navAdd.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            viewAbout.Visibility = navAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowToast(string message, bool isError = false)
        {
            ToastText.Text = message;
            ToastBorder.Background = isError
                ? (Brush)FindResource("DangerBg")
                : (Brush)FindResource("Selected");
            ToastBorder.BorderBrush = isError
                ? (Brush)FindResource("Danger")
                : (Brush)FindResource("Accent");

            ToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var user = WindowsIdentity.GetCurrent().User;
                _rawUserSid = user?.Value ?? string.Empty;
                txtCurrentUserSid.Text = string.IsNullOrEmpty(_rawUserSid) ? "Unknown" : _rawUserSid;
            }
            catch
            {
                txtCurrentUserSid.Text = "Unknown";
            }

            await RefreshListAsync();
        }

        private async Task RefreshListAsync()
        {
            var req = new PipeRequest { Command = "list_programs" };
            var resp = await SendRequestAsync(req);

            emptyPrograms.Visibility = Visibility.Collapsed;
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
                        AccessPolicy = p.SkipSidCheck ? "Все пользователи" : "Только по SID",
                        HashStatus = p.HasHash ? "SHA-256 защищён" : "Без проверки хеша",
                        BadgeBg = p.HasHash
                            ? (Brush)FindResource("Selected")
                            : (Brush)FindResource("Panel"),
                        BadgeFg = p.HasHash
                            ? (Brush)FindResource("Accent")
                            : (Brush)FindResource("Muted")
                    });
                }

                if (_programs.Count == 0)
                    emptyPrograms.Visibility = Visibility.Visible;
            }
            else if (resp != null && resp.ErrorCode == "Unauthorized")
            {
                SetAuthorizedState(false, false);
                _programs.Clear();
            }
            else if (resp != null)
            {
                ShowToast("Ошибка получения списка: " + resp.Message, true);
            }
        }

        private void SetAuthorizedState(bool isAuthorized, bool isAdmin)
        {
            pnlUnauthorized.Visibility = isAuthorized ? Visibility.Collapsed : Visibility.Visible;

            btnLaunch.IsEnabled = isAuthorized;
            btnShortcut.IsEnabled = isAuthorized;
            btnRefresh.IsEnabled = isAuthorized;

            btnDelete.IsEnabled = isAuthorized && isAdmin;
            grpAdd.IsEnabled = isAuthorized && isAdmin;
            navAdd.IsEnabled = isAuthorized && isAdmin;

            if (!isAdmin && navAdd.IsChecked == true)
            {
                navPrograms.IsChecked = true;
            }

            if (isAuthorized)
            {
                statusDot.Fill = (Brush)FindResource("Accent");
                txtStatus.Text = isAdmin
                    ? "Служба активна • Режим администратора (полный доступ)"
                    : "Служба активна • Режим пользователя (только запуск)";

                txtRoleBadge.Text = isAdmin ? "Админ" : "Пользователь";
                txtRoleBadge.Foreground = isAdmin
                    ? (Brush)FindResource("Admin")
                    : (Brush)FindResource("Accent");
                roleBadge.Background = isAdmin
                    ? (Brush)FindResource("AdminBg")
                    : (Brush)FindResource("Selected");
            }
            else
            {
                statusDot.Fill = (Brush)FindResource("Danger");
                txtStatus.Text = "Доступ запрещён • SID не авторизован в службе";

                txtRoleBadge.Text = "Заблокирован";
                txtRoleBadge.Foreground = (Brush)FindResource("Danger");
                roleBadge.Background = (Brush)FindResource("DangerBg");
            }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                var result = MessageBox.Show(
                    $"Удалить программу '{selected.Alias}' из белого списка?",
                    "Подтверждение удаления",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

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
                        ShowToast("Ошибка удаления: " + (resp?.Message ?? "Нет ответа от службы"), true);
                    }
                }
            }
            else
            {
                ShowToast("Выберите программу из списка для удаления.", true);
            }
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Filter = "Поддерживаемые файлы (*.exe;*.bat;*.cmd;*.ps1)|*.exe;*.bat;*.cmd;*.ps1|Исполняемые файлы (*.exe)|*.exe|Скрипты (*.bat;*.cmd;*.ps1)|*.bat;*.cmd;*.ps1|Все файлы (*.*)|*.*"
            };

            if (ofd.ShowDialog() == true)
            {
                txtPath.Text = ofd.FileName;
                if (string.IsNullOrWhiteSpace(txtAlias.Text))
                {
                    txtAlias.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
                }
            }
        }

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtAlias.Text) || string.IsNullOrWhiteSpace(txtPath.Text))
            {
                ShowToast("Заполните Алиас и Путь к файлу.", true);
                return;
            }

            var allowedParams = new List<string>();
            if (!string.IsNullOrWhiteSpace(txtParams.Text))
            {
                foreach (var p in txtParams.Text.Split(','))
                {
                    if (!string.IsNullOrWhiteSpace(p))
                        allowedParams.Add(p.Trim());
                }
            }

            var req = new PipeRequest
            {
                Command = "add_program",
                Alias = txtAlias.Text.Trim(),
                NewPath = txtPath.Text.Trim(),
                NewAllowedParameters = allowedParams,
                CheckHash = chkCheckHash.IsChecked == true,
                SkipSidCheck = chkSkipSidCheck.IsChecked == true
            };

            var resp = await SendRequestAsync(req);
            if (resp != null && resp.Success)
            {
                ShowToast($"Программа '{req.Alias}' успешно добавлена!");
                txtAlias.Clear();
                txtPath.Clear();
                txtParams.Clear();
                chkCheckHash.IsChecked = true;
                chkSkipSidCheck.IsChecked = false;
                navPrograms.IsChecked = true;
                await RefreshListAsync();
            }
            else
            {
                ShowToast("Ошибка добавления: " + (resp?.Message ?? "Нет ответа от службы"), true);
            }
        }

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
        {
            await LaunchSelectedProgramAsync();
        }

        private async void DgPrograms_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem)
            {
                await LaunchSelectedProgramAsync();
            }
        }

        private async Task LaunchSelectedProgramAsync()
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                var req = new PipeRequest { Command = "launch", Alias = selected.Alias };
                var resp = await SendRequestAsync(req);

                if (resp == null || !resp.Success)
                {
                    ShowToast("Ошибка запуска: " + (resp?.Message ?? "Нет ответа от службы"), true);
                }
                else
                {
                    ShowToast($"Запущено '{selected.Alias}' (PID: {resp.ProcessId})");
                }
            }
            else
            {
                ShowToast("Выберите программу из списка для запуска.", true);
            }
        }

        private void BtnShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (dgPrograms.SelectedItem is ProgramItem selected)
            {
                // 1. Показываем пользователю выбор источника (.exe / imageres.dll / SHELL32.dll)
                var sourceDialog = new IconSourceDialog(selected.Path) { Owner = this };
                if (sourceDialog.ShowDialog() != true)
                {
                    return;
                }

                // 2. Открываем системный выбор конкретного значка из выбранного источника
                string iconLocation = IconPicker.PickIconFromSource(this, sourceDialog.SelectedSourcePath);
                if (string.IsNullOrEmpty(iconLocation))
                {
                    return;
                }

                // 3. Создаём ярлык на рабочем столе с выбранным значком
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string shortcutPath = Path.Combine(desktop, $"ElevateGate - Запуск {selected.Alias}.lnk");
                string clientExe = System.Reflection.Assembly.GetExecutingAssembly().Location;

                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    var shortcut = shell.CreateShortcut(shortcutPath);
                    shortcut.TargetPath = clientExe;
                    shortcut.Arguments = $"--run \"{selected.Alias}\" --silent";
                    shortcut.Description = $"Запуск {selected.Alias} через ElevateGate";
                    shortcut.IconLocation = iconLocation;
                    shortcut.Save();

                    ShowToast($"Ярлык «Запуск {selected.Alias}» создан на рабочем столе.");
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
                statusDot.Fill = (Brush)FindResource("Danger");
                txtStatus.Text = "Служба ElevateGate не запущена или не отвечает";
                txtRoleBadge.Text = "Офлайн";
                ShowToast("Служба ElevateGate недоступна.", true);
                return null;
            }
            catch (Exception ex)
            {
                ShowToast("Ошибка соединения: " + ex.Message, true);
                return null;
            }
        }

        private void CopyToClipboard(object sender, MouseButtonEventArgs e)
        {
            if (!string.IsNullOrEmpty(_rawUserSid))
            {
                Clipboard.SetText(_rawUserSid);
                ShowToast($"SID скопирован в буфер обмена: {_rawUserSid}");
            }
        }


    }



    public class ProgramItem
    {
        public string Alias { get; set; }
        public string Path { get; set; }
        public string AccessPolicy { get; set; }
        public string HashStatus { get; set; }
        public Brush BadgeBg { get; set; }
        public Brush BadgeFg { get; set; }
    }
}