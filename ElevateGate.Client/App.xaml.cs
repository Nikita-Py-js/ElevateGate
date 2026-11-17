using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ElevateGate.Shared;

namespace ElevateGate.Client
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Проверяем аргументы: --run "alias" --silent
            if (e.Args.Length >= 3 && e.Args[0] == "--run" && e.Args[2] == "--silent")
            {
                string alias = e.Args[1];

                // Запускаем отправку команды и завершаем приложение
                await RunSilentAsync(alias);
                Shutdown();
                return;
            }

            // Обычный запуск GUI
            var mainWindow = new MainWindow();
            mainWindow.Show();
        }

        private async Task RunSilentAsync(string alias)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", "ElevateGatePipe", PipeDirection.InOut))
                {
                    await client.ConnectAsync(2000);
                    var req = new PipeRequest { Command = "launch", Alias = alias };
                    await PipeProtocol.WriteMessageAsync(client, req, CancellationToken.None);
                    var resp = await PipeProtocol.ReadMessageAsync<LaunchResponse>(client, CancellationToken.None);

                    if (resp == null || !resp.Success)
                    {
                        MessageBox.Show($"Не удалось запустить '{alias}':\n{resp?.Message}",
                            "ElevateGate", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Служба ElevateGate недоступна: " + ex.Message,
                    "ElevateGate", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}